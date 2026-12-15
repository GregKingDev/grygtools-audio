using GrygTools.Utils.Core;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
namespace GrygTools.Audio
{
	[CustomPropertyDrawer(typeof(AudioCollisionTag))]
	public class AudioCollisionTagDrawer : PropertyDrawer
	{
		private int idHash => "AudioCollisionTag".GetHashCode();
		private static Dictionary<int, string> s_OptionsDictionary = new ();
		private static List<string> s_OptionsList = new ();
		private static Dictionary<object, string> s_NameDictionary = new();
		
		private static GrygAudioSettings Settings
		{
			get
			{
				if (s_Settings == null)
				{
					s_Settings = GrygAudioSettings.GetOrCreateSettings();
				}
				return s_Settings;
			}
		}
		private static GrygAudioSettings s_Settings;
		
		static AudioCollisionTagDrawer()
		{
			GrygAudioSettings.CollisionTagsChanged += OnCollisionTagsChanged;
		}

		private static void OnCollisionTagsChanged(bool forceUpdate)
		{
			Populate(forceUpdate);
		}

		private void OnSelect(SerializedProperty property, string stringValue)
		{
			var thing = property.FindPropertyRelative("_value");
			thing.stringValue = stringValue == "-" ? string.Empty : stringValue;
		}
		
		private bool TypeCheck(SerializedProperty property, out string error)
		{
			error = null;
			if (property.type == "AudioCollisionTag")
			{
				return true;
			}
			error = "AudioCollisionTag searchable property must be used on AudioCollisionTag values";
			return false;
		}

		private bool IndexComparison(SerializedProperty property, string stringValue)
		{
			return stringValue == property.FindPropertyRelative("_value").stringValue;
		}

		internal static void Populate(bool forceUpdate = false)
		{
			if (forceUpdate || s_NameDictionary.Count <= 0 ||  Settings.CollisionTags.Count != (s_OptionsList.Count - 1))
			{
				s_OptionsDictionary.Clear();
				s_OptionsList.Clear();
				s_NameDictionary.Clear();
				foreach (string collisionTag in Settings.CollisionTags)
				{
					if(!s_OptionsDictionary.TryAdd(collisionTag.GetHashCode(), collisionTag))
					{
						Logger.LogWarning($"Duplicate collision tag found: {collisionTag}. This tag will be ignored.");
					}
				}
				s_OptionsDictionary.Add("-".GetHashCode(), "-");
				
				s_OptionsList.AddRange(s_OptionsDictionary.Values);
				foreach (string collisionTag in s_OptionsList)
				{
					s_NameDictionary.Add(collisionTag, collisionTag);
				}
			}
		}

		public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (!TypeCheck(property, out string errorString))
            {
                GUIStyle errorStyle = "CN EntryErrorIconSmall";
                Rect r = new Rect(position);
                r.width = errorStyle.fixedWidth;
                position.xMin = r.xMax;
                GUI.Label(r, "", errorStyle);
                GUI.Label(position,  errorString);
                return;
            }

            Populate();
        
            int id = GUIUtility.GetControlID(idHash, FocusType.Keyboard, position);
            
            label = EditorGUI.BeginProperty(position, label, property);
            position = EditorGUI.PrefixLabel(position, id, label);

	        var currentValue = property.FindPropertyRelative("_value").stringValue;
            var buttonText = new GUIContent(currentValue);
            
            if (EditorUtils.DropdownButton(id, position, buttonText))
            {
                Action<int> onSelect = i =>
                {
                    OnSelect(property, s_OptionsList[i]);
                    property.serializedObject.ApplyModifiedProperties();
                };
            
                int index = 0;
                if (!string.IsNullOrEmpty(currentValue))
                {
                    index = s_OptionsList.FindIndex(0, obj => IndexComparison(property, obj));
                }
            
                SearchablePopup.Show(position, s_NameDictionary.Values.ToArray(), index, onSelect);
            }
            EditorGUI.EndProperty();
        }

		public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
		{
			return base.GetPropertyHeight(property, label) * 1;	
		}
	}
}
