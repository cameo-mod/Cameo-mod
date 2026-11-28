#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// TEAM-WAVE-01 slice 1 (rows team_wave_trigger and team_wave_fallback): the pure rules, world-free.
	/// </summary>
	public static class TeamWaveCA
	{
		/// <summary>A map start within this squared distance (cells) of an own or allied player's home is a friendly start (the same 10-cell match as the retreat rally's enemy reference).</summary>
		public const int FriendlyStartRadiusSq = 100;

		/// <summary>
		/// Row team_wave_trigger: the bars of the leader's team ready test. Switch on = the WAVE-MIN floor, defined once for the team and never ratcheted by the age growth;
		/// off = the bars as before (the age-scaled bars of lp_age_min, or WAVE-MIN when that row is off).
		/// </summary>
		public static (int Units, int Value) TriggerBars(bool triggerOn, (int Units, int Value) floor, (int Units, int Value) aged) => triggerOn ? floor : aged;

		/// <summary>
		/// Row team_wave_fallback: the map starts that may hold an enemy, in map order: every start that is not within <see cref="FriendlyStartRadiusSq"/> of an own or allied home.
		/// Public map data; nothing here reads an enemy actor, trait or order.
		/// </summary>
		public static List<(int X, int Y)> EnemyStarts(IEnumerable<(int X, int Y)> starts, IReadOnlyCollection<(int X, int Y)> homes)
		{
			var result = new List<(int X, int Y)>();
			foreach (var start in starts)
			{
				var friendly = false;
				foreach (var home in homes)
				{
					long dx = home.X - start.X;
					long dy = home.Y - start.Y;
					if (dx * dx + dy * dy <= FriendlyStartRadiusSq)
					{
						friendly = true;
						break;
					}
				}

				if (!friendly)
					result.Add(start);
			}

			return result;
		}
	}
}
