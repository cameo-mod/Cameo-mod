#region Copyright & License Information
/*
 * Generals content pack module (Generals Update project).
 */
#endregion

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.Generals.Traits
{
	/// <summary>One sound asking to be heard under a shared limit.</summary>
	public sealed class GeneralsSoundVoice
	{
		/// <summary>The world tick a single clip ends; a loop keeps the largest value and is released by its owner.</summary>
		public int Until = int.MaxValue;

		/// <summary>Squared distance to the middle of the view, kept current by a loop.</summary>
		public long Distance;

		/// <summary>Called when a nearer voice takes this one's place.</summary>
		public Action Silence;
	}

	/// <summary>
	/// Retail's event Limit: at most this many sounds of a group at once, the nearest to the view first.
	/// Sound only: it is kept beside the world, never changes the game, and each player's copy differs.
	/// </summary>
	public sealed class GeneralsSoundLimit
	{
		static readonly ConditionalWeakTable<World, GeneralsSoundLimit> Worlds = new();

		readonly Dictionary<string, List<GeneralsSoundVoice>> groups = new();

		public static GeneralsSoundLimit Of(World world)
		{
			return Worlds.GetValue(world, _ => new GeneralsSoundLimit());
		}

		/// <summary>True while the voice may sound. A voice clearly nearer than the farthest one playing takes its place.</summary>
		public bool Offer(string group, int limit, int tick, GeneralsSoundVoice voice)
		{
			if (!groups.TryGetValue(group, out var playing))
				groups.Add(group, playing = new List<GeneralsSoundVoice>());

			playing.RemoveAll(v => v.Until <= tick);
			if (playing.Contains(voice))
				return true;

			if (playing.Count < limit)
			{
				playing.Add(voice);
				return true;
			}

			var far = 0;
			for (var i = 1; i < playing.Count; i++)
				if (playing[i].Distance > playing[far].Distance)
					far = i;

			// nine tenths of the distance, so two clouds side by side do not trade places every frame
			if (playing.Count == 0 || voice.Distance * 100 >= playing[far].Distance * 81)
				return false;

			var gone = playing[far];
			playing[far] = voice;
			gone.Silence?.Invoke();
			return true;
		}

		public void Release(string group, GeneralsSoundVoice voice)
		{
			if (groups.TryGetValue(group, out var playing))
				playing.Remove(voice);
		}
	}
}
