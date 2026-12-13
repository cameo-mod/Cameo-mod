#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>QUEUE-CAT-01: the engine side of the queue classifier (each buildable's queue memberships from the ruleset) and its bot-roles.log lines.</summary>
	public static class QueueMembershipsCA
	{
		/// <summary>
		/// Each buildable's queue memberships with its facts. The locomotor is resolved by name from the World actor, the way MobileInfo.RulesetLoaded resolves it.
		/// The MobileInfo locomotor object is never read here: it is assigned only in MobileInfo.RulesetLoaded, and this derivation can run before that,
		/// because the Player actor's RulesetLoaded runs inside the same ruleset actor loop.
		/// </summary>
		public static IEnumerable<(string Queue, QueueCategoryCA.BuildableFacts Facts)> From(Ruleset rules)
		{
			var sharesCell = rules.Actors[SystemActors.World].TraitInfos<LocomotorInfo>()
				.GroupBy(li => li.Name)
				.ToDictionary(g => g.Key, g => g.First().SharesCell);
			return rules.Actors.Values.Where(a => !a.Name.StartsWith('^')).SelectMany(a =>
			{
				var mobile = a.TraitInfos<MobileInfo>().FirstOrDefault();
				var facts = new QueueCategoryCA.BuildableFacts(
					mobile != null,
					a.HasTraitInfo<AircraftInfo>(),
					a.HasTraitInfo<BuildingInfo>(),
					mobile?.Locomotor != null && sharesCell.TryGetValue(mobile.Locomotor, out var shares) && shares);
				return a.TraitInfos<BuildableInfo>().SelectMany(b => b.Queue.Select(q => (q, facts)));
			});
		}

		/// <summary>The bot-roles.log lines for the queue sets (the caller holds the BotRoleLog gate). A tied queue is written with its counts and the tie-break result.</summary>
		public static IReadOnlyList<string> LogLines(Ruleset rules) => FormatLines(QueueCategoryCA.Describe(From(rules)));

		public static IReadOnlyList<string> FormatLines(IReadOnlyDictionary<string, QueueCategoryCA.QueueSummary> summaries) =>
			summaries.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value.Tied
				? $"queue {kv.Key} category {kv.Value.Category} buildables {kv.Value.Buildables} TIE counts unit/infantry/aircraft/upgrade/building {string.Join("/", kv.Value.Counts)} resolved to {kv.Value.Category} by tie order"
				: $"queue {kv.Key} category {kv.Value.Category} buildables {kv.Value.Buildables}").ToList();
	}
}
