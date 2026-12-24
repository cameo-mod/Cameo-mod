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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// TECH-BUILD-01. The index says what a structure can unlock. The producer's
	// BuildableItems remains authoritative for faction, prerequisites and tech level.
	sealed class TechBuildIndex
	{
		static readonly ConditionalWeakTable<Ruleset, TechBuildIndex> Cache = new();
		internal static TechBuildIndex AtLoad(Ruleset rules) => Cache.GetValue(rules, static r => new TechBuildIndex(r));

		internal readonly HashSet<string> Providers = new(StringComparer.Ordinal);
		internal readonly HashSet<string> Unlocks = new(StringComparer.Ordinal);
		internal readonly HashSet<string> Strategic = new(StringComparer.Ordinal);

		TechBuildIndex(Ruleset rules)
		{
			var consumers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var actor in rules.Actors.Values)
				foreach (var b in actor.TraitInfos<BuildableInfo>())
					if (b.Queue.Count != 0)
						foreach (var raw in b.Prerequisites)
						{
							var token = TechDepthCA.Positive(raw);
							if (token == null)
								continue;

							if (!consumers.TryAdd(token, actor.Name) && consumers[token] != actor.Name)
								consumers[token] = null; // More than one consumer.
						}

			foreach (var actor in rules.Actors.Values)
			{
				if (!actor.HasTraitInfo<BuildingInfo>() || actor.HasTraitInfo<PlugInfo>())
					continue;

				foreach (var p in actor.TraitInfos<ITechTreePrerequisiteInfo>())
					foreach (var token in p.Prerequisites(actor))
						if (token != null && consumers.TryGetValue(token, out var other) && other != actor.Name)
						{
							Unlocks.Add(actor.Name);
							Providers.Add(actor.Name);
						}

				foreach (var power in actor.TraitInfos<SupportPowerInfo>())
				{
					Providers.Add(actor.Name);
					// A bomber on a normal production airfield must not turn it into a capped silo.
					if (actor.HasTraitInfo<ProductionInfo>() || power.Prerequisites == null)
						continue;

					foreach (var level in power.Prerequisites.Values)
						foreach (var raw in level)
							if (TechDepthCA.Positive(raw) == "techlevel.superweapons")
								Strategic.Add(actor.Name);
				}
			}
		}

#if CAMEO_DEV_LOGGING
		// Static faction projection. Unknown tokens (including captured tech) stay possible.
		internal string LoadRow(Player owner, Ruleset rules)
		{
			var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var faction = owner.Faction.InternalName;
			foreach (var actor in rules.Actors.Values)
				foreach (var p in actor.TraitInfos<ProvidesPrerequisiteInfo>())
					(p.Factions.Count == 0 || p.Factions.Contains(faction) ? allowed : excluded).Add(p.Prerequisite ?? actor.Name);

			excluded.ExceptWith(allowed);
			var providers = new SortedSet<string>(StringComparer.Ordinal);
			var strategic = new SortedSet<string>(StringComparer.Ordinal);
			foreach (var name in Providers)
				foreach (var b in rules.Actors[name].TraitInfos<BuildableInfo>())
				{
					var possible = b.Queue.Count != 0;
					foreach (var raw in b.Prerequisites)
						if (TechDepthCA.Positive(raw) is string token && excluded.Contains(token))
							possible = false;

					if (!possible)
						continue;

					providers.Add(name);
					if (Strategic.Contains(name))
						strategic.Add(name);
				}

			return $"tech_build_load seat={owner.ClientIndex} faction={faction} providers=[{string.Join(",", providers)}] strategic=[{string.Join(",", strategic)}]";
		}
#endif

		internal static int Limit(bool strategic, int limit) =>
			strategic && limit == int.MaxValue ? 1 : limit;
	}

	public partial class BaseBuilderBotModuleCA
	{
		internal readonly TechBuildIndex TechBuildings;
		internal SquadManagerBotModuleCA[] TechManagers = Array.Empty<SquadManagerBotModuleCA>();

		internal static T ActiveTechGuard<T>(T[] managers) where T : class, OpenRA.Traits.IDisabledTrait =>
			managers.FirstEnabledConditionalTraitOrDefault();

		internal bool TechAlreadyStarted(ActorInfo actor) => startLedger.Total(StartKey(actor)) > 0;
	}

	// A producer's fair turn goes to the least recently attempted missing provider.
	// Equal ages prefer prerequisite providers, then strategic payloads, then ordinal name.
	internal readonly record struct TechOffer(string Name, int LastAttempt, bool Strategic) : IComparable<TechOffer>
	{
		public int CompareTo(TechOffer other)
		{
			var age = LastAttempt.CompareTo(other.LastAttempt);
			if (age != 0)
				return age;

			var tier = Strategic.CompareTo(other.Strategic);
			return tier != 0 ? tier : string.CompareOrdinal(Name, other.Name);
		}
	}

	partial class BaseBuilderQueueManagerCA
	{
		readonly List<TechOffer> techOffers = new();
		readonly Dictionary<string, int> techAttempts = new(StringComparer.Ordinal);
		readonly List<string> techDefences = new();
		readonly HashSet<string> techRefineries = new(StringComparer.Ordinal);

		bool TechRef2Due(List<ActorInfo> buildable, bool defence)
		{
			if (!Ref2AnyArmed || baseBuilder.Ref2Finished)
				return false;

			techRefineries.Clear();
			if (defence)
			{
				foreach (var category in baseBuilder.Info.BuildingQueues)
					foreach (var q in AIUtils.FindQueues(player, category))
						foreach (var item in q.BuildableItems())
							if (baseBuilder.Info.RefineryTypes.Contains(item.Name))
								techRefineries.Add(item.Name);
			}
			else
				foreach (var item in buildable)
					techRefineries.Add(item.Name);

			return Ref2Due(techRefineries.Contains);
		}

		internal static string TechGate(bool refinery, bool production, bool power, bool emergency, int bank)
		{
			if (!refinery || !production)
				return "foundation";
			if (!power)
				return "power";
			if (emergency)
				return "core_attack";

			return bank <= 0 ? "cash" : null;
		}

		void PrepareTechTurn(ProductionQueue queue, BaseBuildSnapshot s, List<ActorInfo> buildable, ActorInfo power)
		{
			techOffers.Clear();
#if CAMEO_DEV_LOGGING
			defencePriority = default;
#endif
			techDefences.Clear();
			bool? due = null;
			var info = baseBuilder.Info;
			var index = baseBuilder.TechBuildings;
			foreach (var actor in buildable)
			{
				var name = actor.Name;
				if (BaseBuildPlanCA.CountOf(s, name) > 0 || baseBuilder.TechAlreadyStarted(actor))
					continue;

				if (s.DefenceQueue && IsArmedDefenceInfo(actor))
				{
					if (!NoSpaceBanned(name) && !NavalNeedsWater(actor))
						techDefences.Add(name);
					continue;
				}

				if (!index.Providers.Contains(name) || info.PowerTypes.Contains(name) || info.SiloTypes.Contains(name)
					|| info.RefineryTypes.Contains(name) || info.ConstructionYardTypes.Contains(name)
					|| baseBuilder.IsRepairDepot(actor))
					continue;

				if (NavalNeedsWater(actor) || NoSpaceBanned(name))
					continue;

				if ((index.Strategic.Contains(name) || !index.Unlocks.Contains(name))
					&& (due ??= TechRef2Due(buildable, s.DefenceQueue)) == true)
				{
#if CAMEO_DEV_LOGGING
					s.TechSkip(name, "ref2");
#endif
					continue;
				}

				techOffers.Add(new TechOffer(name, techAttempts.TryGetValue(name, out var tick) ? tick : -1,
					index.Strategic.Contains(name)));
			}

			var mcvNeed = McvNeedNow(s, buildable); // MCV-NEEDS-EARLY-01, null with the row off
			if (techOffers.Count == 0 && mcvNeed == null)
				return;

			var refinery = false;
			var production = false;
			foreach (var pair in pipelineOwned)
			{
				refinery |= info.RefineryTypes.Contains(pair.Key);
				production |= info.ProductionTypes.Contains(pair.Key) || info.BarracksTypes.Contains(pair.Key);
				if (refinery && production)
					break;
			}

			var techGuard = BaseBuilderBotModuleCA.ActiveTechGuard(baseBuilder.TechManagers);
			s.TechHold = TechGate(refinery, production, !s.HardFloorPowerFirst && (!s.HasPowerManager || (playerPower.ExcessPower >= 0 && (playerPower.PowerProvided > 0 || playerPower.PowerDrained == 0))),
				techGuard?.CoreUnderAttackNow == true, s.Bank);
			if (s.TechHold == null)
			{
				s.McvNeed = mcvNeed;
				if (mcvNeed != null && RefineryAheadOfPrerequisite(queue, buildable, power, s, out _) is { } ahead)
				{
					s.McvNeedAhead = ahead.Name;
					s.McvNeedAheadIsPlant = !info.RefineryTypes.Contains(ahead.Name);
				}

				if (techOffers.Count == 0)
					return;

				techOffers.Sort();
				RankDefenceProvider(queue, s, buildable);
				s.TechOffers = techOffers;
				if (techDefences.Count != 0 && BaseBuildTiersCA.Open(BaseBuildStage.S9ExtraDefence, s.TierLine,
					s.Bank, s.LowCashCut, s.SustainedActive, s.DefenceThreatSeen, false, s.ProdCapShort))
					s.TechDefences = techDefences;
			}
		}

		void FinishTechTurn(BaseBuildSnapshot s)
		{
			for (var i = 0; i < s.TechTests; i++)
				techAttempts[techOffers[i].Name] = s.WorldTick;
		}

#if CAMEO_DEV_LOGGING
		readonly ConditionalWeakTable<ProductionQueue, Dictionary<string, (string Reason, string Winner)>> techRows = new();

		void TechDecision(ProductionQueue queue, BaseBuildSnapshot s, BaseBuildStage stage, string winner, string candidate)
		{
			if ((techOffers.Count == 0 && s.TechSkips == null) || !CameoTelemetry.Enabled(world))
				return;

			var sink = world.WorldActor.TraitOrDefault<CameoLogHub>()?.Decisions;
			if (sink?.Enabled != true)
				return;

			if (defencePriority.Provider != null && stage == BaseBuildStage.S5CoreOnce && winner == defencePriority.Provider)
				Log.Write("debug", $"DEFENCE-PREREQ-FIRST tick={world.WorldTick} seat={player.ClientIndex} provider={winner} defence={defencePriority.Defence} cost={defencePriority.Cost}");

			var rows = techRows.GetValue(queue, static _ => new(StringComparer.Ordinal));
			void Emit(string name, string reason)
			{
				if (rows.TryGetValue(name, out var last) && last == (reason, winner))
					return;

				rows[name] = (reason, winner);
				sink.Commit(BotDecisionLine.Begin("decision", world.WorldTick, "base_builder").Str("topic", "tech_build")
					.Int("seat", Array.IndexOf(world.Players, player)).Str("queue", queue.Info.Type)
					.Str("provider", name).Str("winner", winner ?? "").Str("stage", stage.ToString()).Str("reason", reason));
			}

			if (s.TechSkips != null)
				foreach (var skip in s.TechSkips)
					Emit(skip.Key, skip.Key == winner ? "selected" : skip.Value);

			foreach (var offer in techOffers)
				if (s.TechSkips == null || !s.TechSkips.ContainsKey(offer.Name))
					Emit(offer.Name, winner == offer.Name ? "selected" : candidate == offer.Name && winner != null
						? "power_relief" : s.TechHold ?? "other_provider");
		}
#endif
	}
}
