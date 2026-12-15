using System;
using UnityEngine;
using UnityEngine.Audio;

namespace GrygTools.Audio
{
	public class SfxComponent : MonoBehaviour
	{
		private enum SfxState
		{
			Idle = 1,
			Waiting = 2,
			Playing = 3,
			Paused = 4,
			Destroyed = 5
		}
		private int m_ActiveSpatialConfigID = 0;
		
		private AudioSource m_Source = null;
		public AudioSource Source => m_Source;
		
		private string m_SfxName = string.Empty;
		public string SfxName => m_SfxName;
		
		private int m_RequestingObjHash = 0;
		public int RequestingObjHash => m_RequestingObjHash;
		
		private float m_SfxDelayTimer = 0f;
		private float m_SfxTimer = 0f;
		private SfxState m_State = SfxState.Idle;
		
		private int m_Category = 1;
		public int Category => m_Category;
		
		private Action m_Callback;

		private bool m_IsBusy = false;
		public bool IsBusy => m_IsBusy;

		private const float c_MinPitch = 0.01f;

		private Transform m_FollowTarget;
		private bool m_HasFollowTarget;
		
		private void Awake()
		{
			if (m_Source == null && !TryGetComponent(out m_Source))
			{
				m_Source = gameObject.AddComponent<AudioSource>();
			}
		}
		
		internal void SetBusy(bool busy)
		{
			m_IsBusy = busy;
		}
		
		internal void PlaySfx(AudioMixerGroup sfxGroup, AudioClip clip, string clipName, GameObject requestingObj, float vol,
			bool looping, float delay, Action cb, int category, float pitch = 1f)
		{
			m_SfxName = clipName;
			if (requestingObj != null)
			{
				m_RequestingObjHash = requestingObj.GetHashCode();
				m_FollowTarget = requestingObj.transform;
				m_HasFollowTarget = true;
				transform.position = m_FollowTarget.position;
				m_Source.loop = looping;
			}
			else
			{
				m_RequestingObjHash = 0;
				ClearFollowTarget();
				m_Source.loop = false;
			}
			
			gameObject.SetActive(true);
			m_Source.clip = clip;
			this.m_Category = category;
			m_Source.volume = vol;
			m_Source.outputAudioMixerGroup = sfxGroup;
			m_Source.pitch = pitch;
			m_Callback = cb;
			m_SfxDelayTimer = delay;
			m_SfxTimer = 0f;
			
			if (m_SfxDelayTimer <= 0)
			{
				InternalPlaySfx();
			}
			else
			{
				m_State = SfxState.Waiting;
			}
			
			AudioController.Instance.IncrementClipCount(this);
		}
		
		private void InternalPlaySfx()
		{
			m_State = SfxState.Playing;
			m_Source.Play();
			m_SfxTimer = GetPlayDuration();
		}
		
		// Each busy component gets its own Update. If many sounds play at once, this may need to change to a
		// single update loop in AudioController that ticks every busy component, to avoid per-component callbacks.
		private void Update()
		{
			if (m_IsBusy)
			{
				if (m_HasFollowTarget)
				{
					UpdateFollowTarget();
				}

				if (m_State == SfxState.Waiting)
				{
					UpdateWaitingState();
				}
				else if (m_State == SfxState.Playing)
				{
					UpdatePlayingState();
				}
			}
		}

		private void UpdateFollowTarget()
		{
			// Target destroyed or disabled: one-shots finish where they are, loops stop.
			if (m_FollowTarget == null || !m_FollowTarget.gameObject.activeInHierarchy)
			{
				ClearFollowTarget();
				if (m_Source.loop)
				{
					StopSfx();
				}
				return;
			}

			transform.position = m_FollowTarget.position;
		}

		/// <summary>
		/// Real-time length of one play of the clip at the current pitch.
		/// </summary>
		private float GetPlayDuration()
		{
			return m_Source.clip.length / Mathf.Max(Mathf.Abs(m_Source.pitch), c_MinPitch);
		}

		private void ClearFollowTarget()
		{
			m_FollowTarget = null;
			m_HasFollowTarget = false;
		}

		private void UpdateWaitingState()
		{
			m_SfxDelayTimer -= Time.unscaledDeltaTime;
			if (m_SfxDelayTimer <= 0)
			{
				InternalPlaySfx();
			}
		}
		
		private void UpdatePlayingState()
		{
			m_SfxTimer -= Time.unscaledDeltaTime;
			if (m_SfxTimer <= 0)
			{
				if (m_Source.loop)
				{
					m_SfxTimer = GetPlayDuration() + m_SfxTimer;
				}
				else
				{
					OnFinishedPlaying();	
				}
			}
		}
		
		private void OnFinishedPlaying()
		{
			AudioController.Instance.DecrementClipCount(this);
			m_State = SfxState.Idle;
			ClearFollowTarget();
			gameObject.SetActive(false);
			AudioController.Instance.ReturnSfxObject(this);
			m_Callback?.Invoke();
		}

		internal void StopSfx()
		{
			m_Source.Stop();
			AudioController.Instance.DecrementClipCount(this);
			gameObject.SetActive(false);
			AudioController.Instance.ReturnSfxObject(this);
			m_State = SfxState.Idle;
			ClearFollowTarget();
		}
		
		public void Pause()
		{
			if (m_State is SfxState.Playing or SfxState.Waiting)
			{
				m_State = SfxState.Paused;
				m_Source.Pause();
			}
		}

		public void Unpause()
		{
			if (m_State == SfxState.Paused)
			{
				if (m_SfxDelayTimer > 0f)
				{
					m_State = SfxState.Waiting;
				}
				else if (m_SfxTimer > 0)
				{
					m_State = SfxState.Playing;
					m_Source.UnPause();
				}
			}
		}
		
		private void OnDestroy()
		{
			m_Source.Stop();
			m_State = SfxState.Destroyed;
			// During shutdown the controller may already be gone; don't let Instance recreate it.
			AudioController controller = AudioController.ActiveInstance;
			if (controller == null)
			{
				return;
			}
			controller.RemoveSfxCompOnDestroy(this);
			if (m_IsBusy)
			{
				controller.DecrementClipCount(this);
			}
		}
		
		internal void ApplySpatialConfig(SpatialAudioConfig config)
		{
			if (config == null || config.GetInstanceID() == m_ActiveSpatialConfigID) return;
			Logger.Log($"ApplySpatialConfig: {config.name}", this);
			m_ActiveSpatialConfigID = config.GetInstanceID();
			
			// Apply basic settings
			Source.spatialBlend = config.spatialBlend;
			Source.reverbZoneMix = config.reverbZoneMix;
			Source.dopplerLevel = config.dopplerLevel;
			Source.spread = config.spread;
			Source.rolloffMode = config.rolloffMode;
			Source.minDistance = config.minDistance;
			Source.maxDistance = config.maxDistance;

			// Apply the custom 3D graphs if using Custom Rolloff
			if (config.rolloffMode == AudioRolloffMode.Custom)
			{
				Source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, config.volumeCurve);
				Source.SetCustomCurve(AudioSourceCurveType.SpatialBlend, config.spatialBlendCurve);
				Source.SetCustomCurve(AudioSourceCurveType.Spread, config.spreadCurve);
				Source.SetCustomCurve(AudioSourceCurveType.ReverbZoneMix, config.reverbZoneMixCurve);
			}
		}
	}
}