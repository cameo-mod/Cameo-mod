#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// A suggestion for the existing TechBuild01 sort. Never admits, starts or holds an item.
	internal static class DefencePrereqCA
	{
		internal sealed record Node(string Name, int Cost, string[] Needs, string[] Gives, string[] Excludes);
		internal readonly record struct Choice(string Provider, string Defence, long Cost);

		internal static bool Eligible(bool armed, bool defenceQueue, bool opening, bool refinery, int existing) =>
			armed && !defenceQueue && !opening && !refinery && existing == 0;

		internal static Choice Cheapest(List<TechOffer> offers, List<Node> defences, Dictionary<string, List<Node>> providers)
		{
			if (offers.Count == 0)
				return default;

			var best = default(Choice);
			var chosen = new List<Node>();
			var granted = new HashSet<string>(StringComparer.Ordinal);
			var available = new HashSet<string>(StringComparer.Ordinal);
			var remaining = 128;
			foreach (var target in defences)
			{
				if (target.Needs.Length == 0)
					return default;

				Search(target, 0);
				if (remaining < 0)
					return default;
			}

			return best;

			// Expand just the first unmet token. A shared building pays its price once.
			void Search(Node target, long cost)
			{
				if (--remaining < 0 || (best.Provider != null && cost > best.Cost))
					return;

				granted.Clear();
				foreach (var node in chosen)
					granted.UnionWith(node.Gives);

				var missing = Missing(target);
				foreach (var node in chosen)
					missing ??= Missing(node);

				if (missing != null)
				{
					if (!providers.TryGetValue(missing, out var options))
						return;
					if (chosen.Count >= 12)
					{
						remaining = -1;
						return;
					}

					foreach (var option in options)
					{
						if (option.Name == target.Name || chosen.Exists(n => n.Name == option.Name))
							continue;

						chosen.Add(option);
						Search(target, cost + option.Cost);
						chosen.RemoveAt(chosen.Count - 1);
						if (remaining < 0)
							return;
					}

					return;
				}

				if (granted.Overlaps(target.Excludes) || chosen.Exists(n => granted.Overlaps(n.Excludes)))
					return;

				// Reject cycles even if an unrelated first building is already available.
				available.Clear();
				int before;
				do
				{
					before = available.Count;
					foreach (var node in chosen)
						if (available.IsSupersetOf(node.Needs))
							available.UnionWith(node.Gives);
				}
				while (before != available.Count);
				if (!available.IsSupersetOf(granted))
					return;

				foreach (var offer in offers)
				{
					// A refusal moves the provider behind older offers just as in TechBuild01.
					if (offer.LastAttempt != offers[0].LastAttempt)
						break;
					if (!chosen.Exists(n => n.Name == offer.Name && n.Needs.Length == 0))
						continue;

					if (best.Provider == null || cost < best.Cost || (cost == best.Cost &&
						(string.CompareOrdinal(offer.Name, best.Provider) < 0 || (offer.Name == best.Provider &&
							string.CompareOrdinal(target.Name, best.Defence) < 0))))
						best = new Choice(offer.Name, target.Name, cost);
					break;
				}
			}

			string Missing(Node node)
			{
				foreach (var token in node.Needs)
					if (!granted.Contains(token))
						return token;

				return null;
			}
		}

		internal static void Promote(List<TechOffer> offers, Choice choice)
		{
			if (choice.Provider == null)
				return;

			var index = offers.FindIndex(o => o.Name == choice.Provider);
			if (index <= 0)
				return;

			var offer = offers[index];
			offers.RemoveAt(index);
			offers.Insert(0, offer);
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
#if CAMEO_DEV_LOGGING
		DefencePrereqCA.Choice defencePriority;
#endif

		void RankDefenceProvider(ProductionQueue queue, BaseBuildSnapshot snapshot, List<ActorInfo> buildable)
		{
			if (!baseBuilder.DefencePrereqOn || snapshot.DefenceQueue || PipelineArmedDefenceCount() != 0)
				return;

			var opening = baseBuilder.OpeningAllFactionsArmed && !baseBuilder.OpeningBan.Over;
			var refinery = RefineryFirstDueNow || baseBuilder.YardWantsFirstRefinery()
				|| (baseBuilder.RefFirstServiceArmed && baseBuilder.FirstServiceClaim().HasValue) || TechRef2Due(buildable, false);
			if (!DefencePrereqCA.Eligible(baseBuilder.DefencePrereqOn, snapshot.DefenceQueue, opening, refinery, PipelineArmedDefenceCount()))
				return;

			var info = baseBuilder.Info;
			var queues = info.DefenseQueues.Concat(info.BuildingQueues).Distinct()
				.SelectMany(category => AIUtils.FindQueues(player, category)).Distinct().ToList();
			var targets = new List<DefencePrereqCA.Node>();
			var sites = new Dictionary<ActorInfo, bool>();
			var state = new Dictionary<string, bool>(StringComparer.Ordinal);
			bool Has(string raw)
			{
				if (!state.TryGetValue(raw, out var value))
					state[raw] = value = queue.TechTree.HasPrerequisites([raw]);
				return value;
			}

			DefencePrereqCA.Node Describe(ActorInfo actor, int price, string[] gives)
			{
				var b = actor.TraitInfoOrDefault<BuildableInfo>();
				if (b == null)
					return null;

				var needs = new List<string>();
				var excludes = new List<string>();
				foreach (var raw in b.Prerequisites)
					if (TechDepthCA.Positive(raw) is string token)
					{
						if (!Has(raw))
							needs.Add(token);
					}
					else if (!Has(raw))
						return null;
					else
						excludes.Add(raw.TrimStart('~', '!').ToLowerInvariant());

				return new DefencePrereqCA.Node(actor.Name, price, needs.ToArray(), gives, excludes.ToArray());
			}

			foreach (var producer in queues)
				foreach (var actor in producer.AllItems())
				{
					if (!IsArmedDefenceInfo(actor))
						continue;

					// The site gates are manager-wide, but two producers may disagree about tech.
					var first = !sites.TryGetValue(actor, out var eligible);
					if (first)
					{
						eligible = !NavalNeedsWater(actor) && !NoSpaceBanned(actor.Name);
						sites.Add(actor, eligible);
					}

					if (!eligible)
						continue;

					// CanBuild ignores today's bank on pay-up-front queues.
					if (producer.CanBuild(actor))
						return;
					if (first && Describe(actor, 0, []) is { Needs.Length: > 0 } target)
						targets.Add(target);
				}

			if (targets.Count == 0)
				return;

			var providers = new Dictionary<string, List<DefencePrereqCA.Node>>(StringComparer.Ordinal);
			foreach (var producer in queues)
				foreach (var actor in producer.AllItems())
				{
					if (!baseBuilder.TechBuildings.Unlocks.Contains(actor.Name) || BaseBuildPlanCA.CountOf(snapshot, actor.Name) > 0
						|| baseBuilder.TechAlreadyStarted(actor) || NoSpaceBanned(actor.Name) || NavalNeedsWater(actor))
						continue;

					var grants = actor.TraitInfos<ProvidesPrerequisiteInfo>()
						.Where(p => p.RequiresCondition == null && (p.Factions.Count == 0 || p.Factions.Contains(producer.Faction))
							&& p.RequiresPrerequisites.All(Has))
						.Select(p => (string.IsNullOrEmpty(p.Prerequisite) ? actor.Name : p.Prerequisite).ToLowerInvariant())
						.Distinct().ToArray();
					if (grants.Length == 0)
						continue;

					var node = Describe(actor, Math.Max(0, baseBuilder.ProductionCost(producer, actor)), grants);
					if (node == null || (node.Needs.Length == 0 && !producer.CanBuild(actor)))
						continue;

					foreach (var grant in grants)
					{
						if (!providers.TryGetValue(grant, out var options))
							providers.Add(grant, options = new List<DefencePrereqCA.Node>());
						if (!options.Exists(n => n.Name == node.Name && n.Cost == node.Cost && n.Gives.SequenceEqual(node.Gives)))
							options.Add(node);
					}
				}

			var choice = DefencePrereqCA.Cheapest(techOffers, targets, providers);
			DefencePrereqCA.Promote(techOffers, choice);
#if CAMEO_DEV_LOGGING
			defencePriority = choice;
#endif
		}
	}
}
