using GrygTools.Utils.Attributes;
using System;
using UnityEngine;

namespace GrygTools.Audio
{
	[Serializable]
	public class SfxConfig
	{
		[SerializeField]
		[SfxKeyProperty]
		private string m_SfxName;
		public string SfxName => m_SfxName;

		[SerializeField]
		[SfxCategory]
		private int m_SfxCategory;
		public int SfxCategory => m_SfxCategory;

		[SerializeField]
		[Range(0f, 1f)]
		private float m_SfxVolume = 1f;
		public float SfxVolume => m_SfxVolume;
		
		[SerializeField]
		[Min(0)]
		private float m_SfxDelay;
		public float SfxDelay => m_SfxDelay;

		[SerializeField]
		private bool m_Looping;
		public bool Looping => m_Looping;

		[SerializeField]
		private bool m_ForcePlay;
		public bool ForcePlay => m_ForcePlay;

		[SerializeField]
		[MinAndMaxRangeVec2(0.5f, 1.5f)]
		private Vector2 m_PitchRandomization = Vector2.one;
		public Vector2 PitchRandomization => m_PitchRandomization;
		
		[SerializeField]
		private SpatialAudioConfig m_SpatialAudioConfig;
		public SpatialAudioConfig SpatialAudioConfig => m_SpatialAudioConfig;
		
		// Unity runs the field initializers above only through a parameterless constructor.
		public SfxConfig()
		{
		}

		public SfxConfig(SfxConfig source)
		{
			m_SfxName = source.m_SfxName;
			m_SfxCategory = source.m_SfxCategory;
			m_SfxVolume = source.m_SfxVolume;
			m_SfxDelay = source.m_SfxDelay;
			m_Looping = source.m_Looping;
			m_ForcePlay = source.m_ForcePlay;
			m_PitchRandomization = source.m_PitchRandomization;
			m_SpatialAudioConfig = source.m_SpatialAudioConfig;
		}

		public bool IsSet()
		{
			return !string.IsNullOrEmpty(m_SfxName);
		}

		public void PlaySfx(GameObject sourceObject)
		{
			if (!string.IsNullOrEmpty(m_SfxName))
			{
				AudioController.Instance.PlaySfx(this, ForcePlay ? null : sourceObject);
			}
		}

		public void ForcePlaySfx()
		{
			if (!string.IsNullOrEmpty(m_SfxName))
			{
				AudioController.Instance.PlaySfx(this, null);
			}
		}
	}
}