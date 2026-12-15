using GrygTools.AssetManagement;
using GrygTools.Utils.Core;
using System.Collections;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Audio;
using Debug = UnityEngine.Debug;
using Random = UnityEngine.Random;

namespace GrygTools.Audio
{
	// TODO: PlaySfx should return a lightweight handle (component plus generation id) so callers can
	// stop, pause or fade an individual sound. Without one, a looping sfx can only be stopped by
	// destroying or disabling the object it follows.
	public class AudioController : MbSingleton<AudioController>
	{
		internal const float c_MaxSfxVolume = 1f;
		internal const float c_MaxMusicVolume = 1f;

		internal const float c_VolumeLogScalar = 20f;
		// 20 * log10(0.0001) = -80 dB, the AudioMixer's minimum.
		internal const float c_VolumeZeroEquivalent = 0.0001f;

		internal const uint c_MaxConcurrent = 100;
		internal const uint c_PerSfxMaxConcurrent = 5;
		internal const float c_MinTimeSinceLastPlay = 0.01f;
		
		public delegate void SfxEndCallback();
		
		private SfxComponent m_SfxCompTemplate = null;
		private Transform m_SfxPoolTransform = null;
		
		private readonly List<SfxComponent> m_SfxComponentPool = new List<SfxComponent>();

		private readonly Dictionary<int, AudioMixerGroup> m_SfxCategoryToGroup = new();
		private readonly Dictionary<int, SpatialAudioConfig> m_SfxCategoryToSpatialAudioConfig = new();
		
		private readonly Dictionary<string, ClipLibrary> m_ClipsListDictionary =
			new Dictionary<string, ClipLibrary>();

		internal IReadOnlyDictionary<string, ClipLibrary> ClipsListDictionary => m_ClipsListDictionary;

		internal static AudioController ActiveInstance => instance;

		private readonly Dictionary<string, int> m_AudioClipLoadRefCounts = new Dictionary<string, int>();
		private readonly Dictionary<string, uint> m_ConcurrentCountDictionary = new Dictionary<string, uint>();
		public Dictionary<string, uint> ConcurrentCountDictionary => m_ConcurrentCountDictionary;
		private readonly Dictionary<string, uint> m_ConcurrentMaxesDictionary = new Dictionary<string, uint>();
		public Dictionary<string, uint> ConcurrentMaxesDictionary => m_ConcurrentMaxesDictionary;
		
		private readonly Dictionary<string, float> m_MinimumTimeSinceLastPlayDictionary = new Dictionary<string, float>();
		private readonly Dictionary<string, float> m_LastPlayedDictionary = new Dictionary<string, float>();
		
#region music fields
		private Transform m_MusicPoolTransform = null;
		private MusicTrackComponent m_MusicCompTemplate = null;
		
		private readonly Dictionary<int, MusicTrackComponent> m_MusicDictionary = new Dictionary<int, MusicTrackComponent>();
		private MusicTrackComponent m_PlayingTrack = null;

		private AudioMixerGroup m_MusicGroup;
#endregion
		
		private AudioMixer m_MasterMixer;
		private AudioMixer MasterMixer
		{
			get
			{
				m_MasterMixer ??= AudioSettings.Mixer;
				return m_MasterMixer;
			}
		}

		private GrygAudioSettings m_AudioSettings;
		internal GrygAudioSettings AudioSettings
		{
			get
			{
				m_AudioSettings ??= GrygAudioSettings.GetOrCreateSettings();
				return m_AudioSettings;
			}
		}

		[RuntimeInitializeOnLoadMethod]
		static void OnRuntimeInitialized()
		{
			Instance.StartCoroutine(Instance.DelayedLoadVolumeFromSettings());
		}

		protected override void Init()
		{
			m_SfxCategoryToSpatialAudioConfig.Clear();
			m_SfxCategoryToGroup.Clear();
			foreach (SfxCategorySettings category in AudioSettings.SfxCategories)
			{
				if (category.IsMusicGroup)
				{
					m_MusicGroup = category.MixerGroup;
				}
				else
				{
					m_SfxCategoryToGroup.Add(category.Id, category.MixerGroup);
					if (category.SpatialConfigOverride != null)
					{
						m_SfxCategoryToSpatialAudioConfig.Add(category.Id, category.SpatialConfigOverride);
					}
				}
			}
			
			LoadVolumeFromSettings();
			
			Transform trans = transform;
			GameObject sfxPoolObj = new GameObject("SfxPool");
			m_SfxPoolTransform = sfxPoolObj.transform;
			m_SfxPoolTransform.parent = trans;
			
			GameObject musicPoolObj = new GameObject("MusicPool");
			m_MusicPoolTransform = musicPoolObj.transform;
			m_MusicPoolTransform.parent = trans;
			
			GameObject sfxObjTemplate = new GameObject("sfxTemplate");
			sfxObjTemplate.transform.parent = transform;
			m_SfxCompTemplate = sfxObjTemplate.AddComponent<SfxComponent>();
			m_SfxCompTemplate.Source.volume = 1f;
			m_SfxCompTemplate.Source.playOnAwake = false;
			m_SfxCompTemplate.Source.spatialize = false;
			m_SfxCompTemplate.Source.spatialBlend = 0;
			
			GameObject musicObjTemplate = new GameObject("musicTemplate");
			musicObjTemplate.transform.parent = transform;
			m_MusicCompTemplate = musicObjTemplate.AddComponent<MusicTrackComponent>();
			m_MusicCompTemplate.Source.spatialize = false;
			m_MusicCompTemplate.Source.priority = 0;
			m_MusicCompTemplate.Source.spatialBlend = 0;
			
			foreach (MusicPriorityCategory musicCategory in AudioSettings.MusicCategories)
			{
				m_MusicDictionary.Add(musicCategory.Priority, Instantiate(m_MusicCompTemplate, musicPoolObj.transform).Init(musicCategory));
			}
		}
		
		private IEnumerator DelayedLoadVolumeFromSettings()
		{
			yield return 0;
			LoadVolumeFromSettings();
		}

		private void LoadVolumeFromSettings()
		{
			SetMasterVolume(AudioSettings.GetMasterVolume());
			foreach (SfxCategorySettings sfxCategory in AudioSettings.SfxCategories)
			{
				SetSfxVolume(sfxCategory.Id, AudioSettings.GetCategoryVolume(sfxCategory.Id));
			}
		}

		internal bool TryGetClipFromName(string key, out AudioClip clip)
		{
			clip = null;
			if (m_ClipsListDictionary.TryGetValue(key, out ClipLibrary clipLibrary))
			{
				clip = clipLibrary.GetClip();
			}
			
			if (clip != null)
			{
				return true;
			}
			
			return false;
		}
		
		private uint GetMaxConcurrent(string key)
		{
			if (m_ConcurrentMaxesDictionary.TryGetValue(key, out uint count))
			{
				return count;
			}

			return c_MaxConcurrent;
		}

		private bool IsAtMaxConcurrent(string clipName)
		{
			if (m_ConcurrentCountDictionary.TryGetValue(clipName, out uint currentCount))
			{
				if (GetMaxConcurrent(clipName) <= currentCount)
				{
					return true;
				}
			}
			return false;
		}
		
		private bool CheckTimeBetweenPlays(string key)
		{
			if (m_MinimumTimeSinceLastPlayDictionary.TryGetValue(key, out float timeBetweenPlays))
			{
				if (m_LastPlayedDictionary.TryGetValue(key, out float lastPlayed))
				{
					if (Time.realtimeSinceStartup - lastPlayed < timeBetweenPlays)
					{
						return false;
					}
				}
			}

			return true;
		}
		
		public void PlaySfx(SfxConfig config, GameObject sourceObject)
		{
			PlaySfx(config.SfxName, config.ForcePlay ? null : sourceObject, config.SfxCategory, config.Looping, 
				Random.Range(config.PitchRandomization.x, config.PitchRandomization.y), config.SfxVolume, config.SfxDelay, config.SpatialAudioConfig);
		}

		public void ForcePlaySfx(string clipName, int category, bool loop = false, float pitch = 1, float volume = 1f, float delay = 0f, SpatialAudioConfig spatialAudioConfig = null)
		{
			PlaySfx(clipName, null, category, loop, pitch, volume, delay, spatialAudioConfig);
		}
		private static readonly ProfilerMarker s_PlaySfxMarker = new ProfilerMarker("GrygTools.Audio.PlaySfx");

		public void PlaySfx(string clipName, GameObject sourceObject, int category, bool loop = false, float pitch = 1f, float volume = 1f, float delay = 0f,
			SpatialAudioConfig spatialAudioConfig = null)
		{
			using (s_PlaySfxMarker.Auto())
			{
				if (!TryGetClipFromName(clipName, out AudioClip clip))
				{
					Debug.LogWarning($"No Audio Clip loaded for sfxName {clipName}");
					return;
				}

				if (IsAtMaxConcurrent(clipName))
				{
					return;
				}

				if (!CheckTimeBetweenPlays(clipName))
				{
					Logger.Log($"PlaySfx blocked, clipName: {clipName} was played too recently", sourceObject);
					return;
				}

				// Check the group before leasing, so a missing group can't strand a busy component.
				if (!m_SfxCategoryToGroup.TryGetValue(category, out AudioMixerGroup group))
				{
					Debug.LogWarning($"No AudioMixerGroup found for category {category}");
					return;
				}

				SfxComponent sfxComp = LeaseSfxComponent();
				if (spatialAudioConfig == null)
				{
					if (!m_SfxCategoryToSpatialAudioConfig.TryGetValue(category, out spatialAudioConfig))
					{
						spatialAudioConfig = AudioSettings.DefaultSpatialAudioConfig;
					}
				}
				sfxComp.ApplySpatialConfig(spatialAudioConfig);
				m_LastPlayedDictionary[clipName] = Time.realtimeSinceStartup;

				Logger.Log($"Playing Sfx: Key: {clipName} Clip: {clip.name} category: {category}", clip);
				sfxComp.PlaySfx(group, clip, clipName, sourceObject, volume, loop, delay, null, category, pitch);
			}
		}

		internal void IncrementClipCount(SfxComponent comp)
		{
			if (m_ConcurrentCountDictionary.ContainsKey(comp.SfxName))
			{
				m_ConcurrentCountDictionary[comp.SfxName]++;
			}
			else
			{
				m_ConcurrentCountDictionary[comp.SfxName] = 1;
			}
		}
		
		internal void DecrementClipCount(SfxComponent comp)
		{
			if (m_ConcurrentCountDictionary[comp.SfxName] > 0)
			{
				m_ConcurrentCountDictionary[comp.SfxName]--;
			}
		}
		
		private SfxComponent LeaseSfxComponent()
		{
			for (int i = m_SfxComponentPool.Count - 1; i >= 0; i--)
			{
				if (!m_SfxComponentPool[i].IsBusy)
				{
					m_SfxComponentPool[i].SetBusy(true);
					m_SfxComponentPool[i].gameObject.SetActive(true);

					return m_SfxComponentPool[i];
				}
			}

			SfxComponent newComp = Instantiate(m_SfxCompTemplate, m_SfxPoolTransform);

			newComp.Source.volume = 1f;
			newComp.ApplySpatialConfig(AudioSettings.DefaultSpatialAudioConfig);
			newComp.SetBusy(true);
			m_SfxComponentPool.Add(newComp);

			return newComp;
		}
		
		internal void ReturnSfxObject(SfxComponent comp)
		{
			Transform sourceTransform = comp.transform;
			sourceTransform.parent = m_SfxPoolTransform;
			sourceTransform.position = m_SfxPoolTransform.position;
			comp.SetBusy(false);
		}
		
		/// <summary>
		/// Counts are keyed by GUID (plus sub-object name) so separate AssetReferences to the same clip
		/// share one count, matching how AddressableManager keys its cache.
		/// </summary>
		private static string GetClipKey(AssetReference reference)
		{
			return reference.RuntimeKey.ToString();
		}

		internal void RemoveSfxCompOnDestroy(SfxComponent comp)
		{
			m_SfxComponentPool.Remove(comp);
		}

		public void LoadAudioConfig(IEnumerable<AudioClipConfig> configs)
		{
			foreach (AudioClipConfig config in configs)
			{
				LoadAudioConfig(config);
			}
		}

		public void LoadAudioConfig(AudioClipConfig config)
		{
			foreach (AudioClipConfigEntry entry in config.Entries)
			{
				if (entry.Reference == null || !entry.Reference.RuntimeKeyIsValid())
				{
					continue;
				}
				if (string.IsNullOrEmpty(entry.Key))
				{
					continue;
				}
				var loadedClip = AddressableManager.Instance.LoadAssetReference<AudioClip>(entry.Reference);
				if (loadedClip == null)
				{
					continue;
				}
			
				string clipKey = GetClipKey(entry.Reference);
				if (!m_AudioClipLoadRefCounts.TryAdd(clipKey, 1))
				{
					m_AudioClipLoadRefCounts[clipKey]++;
				}
		
				m_ConcurrentMaxesDictionary[entry.Key] =
					entry.MaxSimultaneous <= 0 ? c_PerSfxMaxConcurrent : entry.MaxSimultaneous;
				m_MinimumTimeSinceLastPlayDictionary[entry.Key] = entry.MinTimeBetweenPlays;
		
				loadedClip.LoadAudioData();
		
				if (!m_ClipsListDictionary.TryGetValue(entry.Key, out ClipLibrary clipLibrary))
				{
					clipLibrary = new();
					m_ClipsListDictionary[entry.Key] = clipLibrary;
				}
				clipLibrary.AddClip(entry.Weight, loadedClip);
			}
		}

		public async UniTask LoadAudioConfigAsync(IEnumerable<AudioClipConfig> configs)
		{
			List<UniTask> loadTasks = new List<UniTask>();
			foreach (AudioClipConfig config in configs)
			{
				loadTasks.Add(LoadAudioConfigAsync(config));
			}
			await UniTask.WhenAll(loadTasks);
		}

		public async UniTask LoadAudioConfigAsync(AudioClipConfig config)
		{
			List<UniTask<AudioClip>> loadTasks = new List<UniTask<AudioClip>>();
			List<AudioClipConfigEntry> loadEntries = new List<AudioClipConfigEntry>();
			foreach (AudioClipConfigEntry entry in config.Entries)
			{
				if (entry.Reference == null || !entry.Reference.RuntimeKeyIsValid())
				{
					continue;
				}
				if (string.IsNullOrEmpty(entry.Key))
				{
					continue;
				}
				loadTasks.Add(AddressableManager.Instance.LoadAssetReferenceAsync<AudioClip>(entry.Reference));
				loadEntries.Add(entry);
			}
			AudioClip[] loadedClips = await UniTask.WhenAll(loadTasks);

			for (int i = 0; i < loadedClips.Length; i++)
			{
				AudioClip loadedClip = loadedClips[i];
				AudioClipConfigEntry entry = loadEntries[i];
				if (loadedClip == null)
				{
					continue;
				}
				string clipKey = GetClipKey(entry.Reference);
				if (!m_AudioClipLoadRefCounts.TryAdd(clipKey, 1))
				{
					m_AudioClipLoadRefCounts[clipKey]++;
				}

				m_ConcurrentMaxesDictionary[entry.Key] =
					entry.MaxSimultaneous <= 0 ? c_PerSfxMaxConcurrent : entry.MaxSimultaneous;
				m_MinimumTimeSinceLastPlayDictionary[entry.Key] = entry.MinTimeBetweenPlays;
			
				loadedClip.LoadAudioData();
			
				if (!m_ClipsListDictionary.TryGetValue(entry.Key, out ClipLibrary clipLibrary))
				{
					clipLibrary = new();
					m_ClipsListDictionary[entry.Key] = clipLibrary;
				}
				clipLibrary.AddClip(entry.Weight, loadedClip);
			}
		}
		
		public void UnloadAudioConfig(AudioClipConfig config)
		{
			InternalUnloadClipList(config.Entries);
		}
		
		public void UnloadAudioConfig(IEnumerable<AudioClipConfig> configs)
		{
			foreach (AudioClipConfig config in configs)
			{
				UnloadAudioConfig(config);
			}
		}
		
		private void InternalUnloadClipList(List<AudioClipConfigEntry> entries)
		{
			foreach (AudioClipConfigEntry entry in entries)
			{
				if (entry.Reference == null || string.IsNullOrEmpty(entry.Key))
				{
					continue;
				}

				string clipKey = GetClipKey(entry.Reference);
				if (!m_AudioClipLoadRefCounts.TryGetValue(clipKey, out int refCount))
				{
					continue;
				}

				AddressableManager.Instance.TryGetIfLoaded(entry.Reference, out AudioClip loadedClip);

				// Each load added one library entry, so each unload removes one.
				if (loadedClip != null && m_ClipsListDictionary.TryGetValue(entry.Key, out ClipLibrary clipLibrary)
				    && clipLibrary != null)
				{
					clipLibrary.RemoveClip(entry.Weight, loadedClip);
					if (clipLibrary.Count <= 0)
					{
						m_ClipsListDictionary.Remove(entry.Key);
					}
				}

				refCount--;
				if (refCount <= 0)
				{
					if (loadedClip != null)
					{
						StopClipPlayback(loadedClip);
						loadedClip.UnloadAudioData();
					}
					m_AudioClipLoadRefCounts.Remove(clipKey);
				}
				else
				{
					m_AudioClipLoadRefCounts[clipKey] = refCount;
				}

				// AddressableManager is reference counted, so release once for every load.
				AddressableManager.Instance.ReleaseAssetReference(entry.Reference);
			}
		}

		/// <summary>
		/// Stops every sfx and music track playing this clip, so it can be unloaded safely.
		/// </summary>
		private void StopClipPlayback(AudioClip clip)
		{
			for (int i = m_SfxComponentPool.Count - 1; i >= 0; i--)
			{
				SfxComponent sfxComp = m_SfxComponentPool[i];
				if (sfxComp.IsBusy && sfxComp.Source.clip == clip)
				{
					sfxComp.StopSfx();
				}
			}

			foreach (MusicTrackComponent track in m_MusicDictionary.Values)
			{
				if (track.IsBusy && track.Source.clip == clip)
				{
					StopTrackComponent(track, 0f);
				}
			}
		}

		public float GetMasterVolume()
		{
			return AudioSettings.GetMasterVolume();
		}
		
		public void SetMasterVolume(float newVolume) 
		{
			float adjustedVolume = AudioSettings.GetMasterMute() ? c_VolumeZeroEquivalent : Mathf.Clamp(newVolume, c_VolumeZeroEquivalent, 1);
			MasterMixer.SetFloat(AudioSettings.MasterVolumeParameterName, Mathf.Log10(adjustedVolume) * c_VolumeLogScalar);
			AudioSettings.SetMasterVolume(newVolume);
		}
		
		public void SetMasterMute(bool mute)
		{
			AudioSettings.SetMasterMute(mute);
			SetMasterVolume(AudioSettings.GetMasterVolume());
		}

		public void SetCategoryMute(int category, bool mute)
		{
			AudioSettings.SetCategoryMute(category, mute);
			SetSfxVolume(category, AudioSettings.GetCategoryVolume(category));
		}

		public float GetCategoryVolume(int category)
		{
			return AudioSettings.GetCategoryVolume(category);
		}

		public void SetMusicVolume(float volume)
		{
			foreach (SfxCategorySettings category in AudioSettings.SfxCategories)
			{
				if (category.IsMusicGroup)
				{
					SetSfxVolume(category.Id, volume);
				}
			}
		}
		
		public float GetMusicVolume()
		{
			foreach (SfxCategorySettings category in AudioSettings.SfxCategories)
			{
				if (category.IsMusicGroup)
				{
					return GetCategoryVolume(category.Id);
				}
			}

			return 1f;
		}
		
		public void SetMusicMute(bool mute)
		{
			foreach (SfxCategorySettings category in AudioSettings.SfxCategories)
			{
				if (category.IsMusicGroup)
				{
					SetCategoryMute(category.Id, mute);
				}
			}
		}
		
		public void SetSfxVolume(int category, float newVolume)
		{
			float adjustedVolume = AudioSettings.GetCategoryMute(category) ? c_VolumeZeroEquivalent : Mathf.Clamp(newVolume, c_VolumeZeroEquivalent, c_MaxSfxVolume);
			
			AudioSettings.SetCategoryVolume(category, newVolume);
			SfxCategorySettings data = AudioSettings.GetCategoryData(category);
			if (data != null)
			{
				MasterMixer.SetFloat(data.VolumeParameterName, Mathf.Log10(adjustedVolume) * c_VolumeLogScalar);
			}
		}
		
#region music
		public void PlayTrack(MusicConfig config, SfxEndCallback onEndCallback = null)
		{
			if (config == null || !config.IsSet())
			{
				Debug.LogWarning("MusicConfig was null or no track was set.");
				return;
			}
			
			PlayTrack(config.TrackName, config.Priority, config.TrackVolume, config.Looping, config.CrossFadeTime, onEndCallback, config.StartOffset);
		}
		
		public void PlayTrack(string clipName, int priority, float vol = 1f, bool loop = true, float crossFadeTime = 0,
			SfxEndCallback onEndCallback = null, float startOffset = 0f)
		{
			InternalPlayTrack(clipName, priority, vol, loop, crossFadeTime, onEndCallback, startOffset);
		}
		
		private void InternalPlayTrack(string clipName, int priority, float vol = 1f, bool loop = true,
			float crossFadeTime = 0, SfxEndCallback onEndCallback = null, float startOffset = 0f)
		{
			if (TryGetClipFromName(clipName, out AudioClip clip))
			{
				if(m_MusicDictionary.TryGetValue(priority, out MusicTrackComponent targetComponent))
				{
					//Check if track is playing or waiting to play at that priority, try to resume the track if waiting on priority
					if (targetComponent.TrackName == clipName)
					{
						if (targetComponent.IsPlaying() || targetComponent.IsWaitingOnPriority)
						{
							ResumeNextPriority();
							return;
						}
					}

					//If there is no track playing or the priority attempting to play is not busy play this track now
					if (m_PlayingTrack == null || !m_PlayingTrack.IsBusy)
					{
						Logger.Log($"Playing Music: clipName: {clipName} clip: {clip.name} priority: {priority}", clip);
						targetComponent.PlayTrack(m_MusicGroup, clip, clipName, crossFadeTime / 2, vol, loop, onEndCallback, true, startOffset);
						m_PlayingTrack = targetComponent;
					}
					else if(priority >= m_PlayingTrack.Priority)
					{
						Logger.Log($"Transitioning to Music: clipName: {clipName} clip: {clip.name} priority: {priority}", clip);
						targetComponent.SetTrackData(m_MusicGroup, clip, clipName, vol, loop, onEndCallback, startOffset);
						
						m_PlayingTrack.FadeOut(crossFadeTime / 2, () =>
						{
							m_PlayingTrack.SuspendTrack();
							ResumeNextPriority(crossFadeTime / 2);
						});
					}
					else // set data, do not transition to track
					{
						Logger.Log($"Track is not highest priority setting track data: clipName: {clipName} clip: {clip.name} priority: {priority}", clip);
						targetComponent.SetTrackData(m_MusicGroup, clip, clipName, vol, loop, onEndCallback, startOffset);
					}
				}
			}
		}
		
		public void SuspendAllMusic()
		{
			m_PlayingTrack = null;
			foreach (KeyValuePair<int,MusicTrackComponent> pair in m_MusicDictionary)
			{
				if (pair.Value.IsPlaying())
				{
					pair.Value.SuspendTrack();
				}
			}
		}

		public void ResumeMusic()
		{
			ResumeNextPriority();
		}

		internal void ResumeNextPriority(float fadeTime = 0f)
		{
			
			for (int i = AudioSettings.MusicCategories.Count - 1; i >= 0; i--)
			{
				if (m_MusicDictionary.TryGetValue(AudioSettings.MusicCategories[i].Priority, out MusicTrackComponent track))
				{
					//If a valid track is already playing then there is no need to resume
					if (track.IsPlaying())
					{
						return;
					}
					
					if (track.IsWaitingOnPriority)
					{
						Logger.Log($"Resuming Music: clipName: {track.TrackName} priority: {track.Priority}", track);
						track.Unpause(fadeTime != 0 ? fadeTime : track.FadeInTime);
						m_PlayingTrack = track;
						return;
					}
				}
			}
		}

		public void StopTrack(MusicConfig config, bool fadeOut = false)
		{
			if (config == null || !config.IsSet())
			{
				Debug.LogWarning("Music config is null or no track is set.");
				return;
			}

			StopTrack(config.TrackName, fadeOut ? config.CrossFadeTime / 2 : 0f);
		}

		public void StopTrack(string trackName, float fadeTime = 0f)
		{
			foreach (KeyValuePair<int,MusicTrackComponent> pair in m_MusicDictionary)
			{
				if (pair.Value.TrackName == trackName)
				{
					StopTrackComponent(pair.Value, fadeTime);
					return;
				}
			}
		}

		public void StopTrackByPriority(int priority, float fadeTime = 0f)
		{
			if (m_MusicDictionary.TryGetValue(priority, out MusicTrackComponent track))
			{
				StopTrackComponent(track, fadeTime);
			}
		}

		/// <summary>
		/// Stops a track. If it is the one playing, it fades out first and the next priority resumes.
		/// </summary>
		private void StopTrackComponent(MusicTrackComponent track, float fadeTime)
		{
			if (track != m_PlayingTrack)
			{
				track.StopTrack();
				return;
			}

			if (fadeTime > 0f)
			{
				track.FadeOut(fadeTime, () =>
				{
					track.StopTrack();
					ResumeNextPriority(fadeTime);
				});
			}
			else
			{
				track.StopTrack();
				ResumeNextPriority();
			}
		}

		public void StopAllTracks()
		{
			foreach (KeyValuePair<int,MusicTrackComponent> pair in m_MusicDictionary)
			{
				pair.Value.StopTrack();
			}
		}

		public void SetTrackPosition(string trackName, float position)
		{
			foreach (MusicTrackComponent trackComponent in m_MusicDictionary.Values)
			{
				if (trackComponent.TrackName.Equals(trackName))
				{
					trackComponent.SetPosition(position);
				}
			}
		}

		public void SetTrackPosition(MusicConfig config, float position)
		{
			SetTrackPosition(config.Priority, position);
		}
		
		public void SetTrackPosition(int trackType, float position)
		{
			if (m_MusicDictionary.TryGetValue(trackType, out MusicTrackComponent track))
			{
				track.SetPosition(position);
			}
		}

		public void SetPlayingTrackPosition(float position)
		{
			if (m_PlayingTrack == null || !m_PlayingTrack.IsBusy)
			{
				Debug.LogWarning("SetPlayingTrackPosition called with no music track playing.");
				return;
			}
			m_PlayingTrack.SetPosition(position);
		}
#endregion music

#region collision sfx lookup
		internal bool TryGetSfxKeyForTagTagCollision(float impulse, AudioCollisionTag tag1, AudioCollisionTag tag2, out SfxConfig sfxConfig,
			AudioTagCollisionConfig config = null)
		{
			sfxConfig = null;
			if(TryGetTagTagCollisionSfxDictForImpulse(impulse, out var collisionSfxDict, config))
			{
				if (collisionSfxDict.TryGetValue((tag1, tag2), out sfxConfig) || collisionSfxDict.TryGetValue((tag2, tag1), out sfxConfig))
				{
					return true;
				}
			}
			return false;
		}
		
		internal bool TryGetTagTagCollisionSfxDictForImpulse(float impulse, 
			out Dictionary<(AudioCollisionTag, AudioCollisionTag), SfxConfig> collisionSfxDict, AudioTagCollisionConfig config = null)
		{
			config = config == null ? AudioSettings.DefaultAudioTagCollisionConfig : config;
			var impulseRanges = config.ImpulseRanges;
			for (int i = 0; i < impulseRanges.Length; i++)
			{
				var range = impulseRanges[i];
				if (impulse >= range.m_ImpulseRange.x && impulse <= range.m_ImpulseRange.y)
				{
					collisionSfxDict = config.PerRangeTagTagLookup[i];
					return true;
				}
			}
			collisionSfxDict = null;
			return false;
		}
		
		internal bool TryGetSfxKeyForTagTextureCollision(float impulse, AudioCollisionTag audioTag, Texture texture, out SfxConfig sfxConfig, AudioTagCollisionConfig config = null)
		{
			config = config == null ? AudioSettings.DefaultAudioTagCollisionConfig : config;
			sfxConfig = null;
			if (texture == null)
			{
				return false;
			}
			if (config.TextureTagLookup.TryGetValue(texture, out var textureTag))
			{
				return TryGetSfxKeyForTagTagCollision(impulse, audioTag, textureTag, out sfxConfig, config);
			}
			return false;
		}
		
		internal bool TryGetSfxKeyForTagPhysMatCollision(float impulse, AudioCollisionTag audioTag, PhysicsMaterial physicsMaterial, 
			out SfxConfig sfxConfig, AudioTagCollisionConfig config = null)
		{
			config = config == null ? AudioSettings.DefaultAudioTagCollisionConfig : config;
			sfxConfig = null;
			if (physicsMaterial == null)
			{
				return false;
			}
			if (config.PhysMatTagLookup.TryGetValue(physicsMaterial, out var physMatTag))
			{
				return TryGetSfxKeyForTagTagCollision(impulse, audioTag, physMatTag, out sfxConfig, config);
			}
			return false;
		}
		
		internal bool TryGetSfxKeyForTagUnityTagCollision(float impulse, AudioCollisionTag audioTag, string unityTag, out SfxConfig sfxConfig,
			AudioTagCollisionConfig config = null)
		{
			config = config == null ? AudioSettings.DefaultAudioTagCollisionConfig : config;
			sfxConfig = null;
			if (unityTag == null)
			{
				return false;
			}
			if (config.UnityTagLookup.TryGetValue(unityTag, out var unityTagTag))
			{
				return TryGetSfxKeyForTagTagCollision(impulse, audioTag, unityTagTag, out sfxConfig, config);
			}
			return false;
		}
		
		internal bool TryGetAudioTagForTexture(Texture texture, out AudioCollisionTag audioTag, AudioTagCollisionConfig config = null)
		{
			config = config == null ? AudioSettings.DefaultAudioTagCollisionConfig : config;
			if (texture == null)
			{
				audioTag = default;
				return false;
			}
			return config.TextureTagLookup.TryGetValue(texture, out audioTag);
		}
		
		internal bool TryGetAudioTagForPhysicsMaterial(PhysicsMaterial physicsMaterial, out AudioCollisionTag audioTag, AudioTagCollisionConfig config = null)
		{
			config = config == null ? AudioSettings.DefaultAudioTagCollisionConfig : config;
			if (physicsMaterial == null)
			{
				audioTag = default;
				return false;
			}
			return config.PhysMatTagLookup.TryGetValue(physicsMaterial, out audioTag);
		}
		
		internal bool TryGetAudioTagForUnityTag(string unityTag, out AudioCollisionTag audioTag, AudioTagCollisionConfig config = null)
		{
			config = config == null ? AudioSettings.DefaultAudioTagCollisionConfig : config;
			if (unityTag == null)
			{
				audioTag = default;
				return false;
			}
			return config.UnityTagLookup.TryGetValue(unityTag, out audioTag);
		}
#endregion
	}
}