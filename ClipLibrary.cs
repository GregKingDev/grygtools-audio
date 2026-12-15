using System.Collections.Generic;
using UnityEngine;

namespace GrygTools.Audio
{
	public class ClipLibrary
	{
		private readonly List<(int Weight, AudioClip Clip)> m_Clips = new List<(int Weight, AudioClip Clip)>();
		private int m_TotalWeight = 0;
		public int Count => m_Clips.Count;

		internal IReadOnlyList<(int Weight, AudioClip Clip)> Clips => m_Clips;

		public void AddClip(int weight, AudioClip clip)
		{
			m_Clips.Add((weight, clip));
			m_TotalWeight += weight;
		}

		/// <summary>
		/// Removes one entry with this weight and clip. Returns false if there is none.
		/// </summary>
		public bool RemoveClip(int weight, AudioClip clip)
		{
			for (int i = m_Clips.Count - 1; i >= 0; i--)
			{
				if (m_Clips[i].Weight == weight && m_Clips[i].Clip == clip)
				{
					m_TotalWeight -= weight;
					m_Clips.RemoveAt(i);
					return true;
				}
			}
			return false;
		}

		public AudioClip GetClip()
		{
			if (m_TotalWeight <= 0)
			{
				return null;
			}
			int roll = Random.Range(0, m_TotalWeight);
			for (int i = 0; i < m_Clips.Count; i++)
			{
				roll -= m_Clips[i].Weight;
				if (roll < 0)
				{
					return m_Clips[i].Clip;
				}
			}
			return null;
		}
	}
}
