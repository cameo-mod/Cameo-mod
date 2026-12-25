#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT_ARMY_ESTIMATE_AND_CONTEST_RAMP_DESIGN_02 section 2 (slice E0, shadow only): the world-free core of the enemy-army estimate for ONE enemy.
	/// It keeps (a) the mobile combat units the bot has lost sight of but not seen die (Unlocated: alive, place unknown), with the age decay of 2.3, and
	/// (b) the latent pool of 2.4: credits of army the enemy has built that the bot never saw. Integer maths, fixed iteration-free sums, no RNG, no actor,
	/// no player, no world: the host feeds it sightings, forget events, death evidence and one <see cref="Advance"/> per memory pass.
	/// Fog honesty: the core is told about deaths only through <see cref="Removed"/>, which the host calls from evidence the bot may have (a kill credit, or a
	/// death in the team's view judged at the tick of death); it never learns anything about an enemy actor on its own.
	/// </summary>
	internal sealed class EnemyArmyEstimateCore
	{
		/// <summary>Why a record left the estimate (the `removed_by` DEV counters, design 2.2).</summary>
		public enum RemovalKind
		{
			Kill,
			SeenDying,
			Age,

			/// <summary>E1 N4: a Located record the host dropped by its unit timeout with the cell out of view (the old rule: the unit leaves the estimate).</summary>
			Timeout,
		}

		/// <summary>The learned knobs of section 4 that the core reads (priors; integer).</summary>
		public sealed class Settings
		{
			public int HoldTicks = 3000;
			public int MemoryTicks = 12000;
			public int UnseenCapTicks = 4500;
			public int EnemyProdMirrorPermille = 1000;

			// N7 (Workhorse D-condition): the army share of the bot's own spend never falls below this floor, so a cash-starved bot does not shrink the economy term.
			public int ArmySpendShareFloorPermille = 500;
			public int RemovedFilterCapacity = 512;
		}

		/// <summary>What the host measures for one pass. Own data and remembered enemy counts only; nothing here reads the enemy.</summary>
		public readonly struct Inputs
		{
			public readonly int RememberedProductionBuildings;
			public readonly int RememberedRefineries;
			public readonly int RememberedHarvesters;
			public readonly int OwnProductionBuildings;
			public readonly int OwnRefineries;
			public readonly int OwnHarvesters;

			/// <summary>True while no cell of the enemy's base core was in the team's view within est.base_stale_ticks (then the own counts are assumed as a floor).</summary>
			public readonly bool CoreStale;

			/// <summary>The bot's own army value produced per tick per own production building over the last 3000 ticks, times 1000.</summary>
			public readonly long OwnRatePerBuildingMilli;

			/// <summary>Public-rules income of one refinery / one harvester per tick, times 1000 (N7: from the rules, not from the bot's realised income).</summary>
			public readonly long IncomePerRefineryMilli;
			public readonly long IncomePerHarvesterMilli;

			/// <summary>The bot's own army share of its spend over the same 3000 ticks, per mille (the core applies the floor).</summary>
			public readonly int OwnArmySpendSharePermille;

			/// <summary>How many units of the harvester inputs make one harvester: 1 = a number of harvesters, 1000 = the worth in thousandths (HarvesterWorthCA).</summary>
			public readonly int HarvesterUnit;

			public Inputs(int rememberedProductionBuildings, int rememberedRefineries, int rememberedHarvesters,
				int ownProductionBuildings, int ownRefineries, int ownHarvesters, bool coreStale,
				long ownRatePerBuildingMilli, long incomePerRefineryMilli, long incomePerHarvesterMilli, int ownArmySpendSharePermille,
				int harvesterUnit = 1)
			{
				RememberedProductionBuildings = rememberedProductionBuildings;
				RememberedRefineries = rememberedRefineries;
				RememberedHarvesters = rememberedHarvesters;
				OwnProductionBuildings = ownProductionBuildings;
				OwnRefineries = ownRefineries;
				OwnHarvesters = ownHarvesters;
				CoreStale = coreStale;
				OwnRatePerBuildingMilli = ownRatePerBuildingMilli;
				IncomePerRefineryMilli = incomePerRefineryMilli;
				IncomePerHarvesterMilli = incomePerHarvesterMilli;
				OwnArmySpendSharePermille = ownArmySpendSharePermille;
				HarvesterUnit = harvesterUnit;
			}
		}

		/// <summary>One pass's numbers, for the DEV `enemy_estimate` row.</summary>
		public readonly struct Snapshot
		{
			public readonly long Unlocated;
			public readonly long Unseen;
			public readonly long BuildingRateMilli;
			public readonly long EconRateMilli;
			public readonly int ProductionBuildings;
			public readonly bool CoreStale;
			public readonly int UnlocatedCount;

			public Snapshot(long unlocated, long unseen, long buildingRateMilli, long econRateMilli, int productionBuildings, bool coreStale, int unlocatedCount)
			{
				Unlocated = unlocated;
				Unseen = unseen;
				BuildingRateMilli = buildingRateMilli;
				EconRateMilli = econRateMilli;
				ProductionBuildings = productionBuildings;
				CoreStale = coreStale;
				UnlocatedCount = unlocatedCount;
			}
		}

		sealed class Lost
		{
			public int Value;
			public int LastSeenTick;
		}

		readonly Settings settings;
		readonly Dictionary<uint, Lost> unlocated = new();
		readonly HashSet<uint> removedFilter = new();
		readonly Queue<uint> removedOrder = new();

		// Credits times 1000, so a fractional per-tick rate accumulates exactly (no float, no drift).
		long unseenMilli;
		long rateMilli;
		long buildingRateMilli;
		long econRateMilli;
		int productionBuildings;
		bool coreStale;

		public int RemovedByKill { get; private set; }
		public int RemovedBySeenDying { get; private set; }
		public int RemovedByAge { get; private set; }
		public int RemovedByTimeout { get; private set; }

		/// <summary>E1 F3: ids that left this enemy because the unit changed owner (sighted under another owner, or now owned by the viewer's team). Not a removal: no death filter, the pool untouched.</summary>
		public int OwnerChanges { get; private set; }

		/// <summary>E1 F2: kills by the bot's own units that no team member saw and that the learned trust did not take out in full (est.kill_blind_trust_permille below 1000).</summary>
		public int KillBlind { get; private set; }

		/// <summary>Credits a first sighting took out of the pool that the pool did not hold (a unit older than the pool, or beyond the cap): the model error, measurable (design 2.4).</summary>
		public long UnseenSubtractedBeyondPool { get; private set; }

		/// <summary>How many Unlocated records became Located again (a unit seen again is counted once).</summary>
		public int Relocated { get; private set; }

		public EnemyArmyEstimateCore(Settings settings = null)
		{
			this.settings = settings ?? new Settings();
		}

		public Settings Config => settings;

		public int UnlocatedCount => unlocated.Count;

		public long Unseen => unseenMilli / 1000;

		/// <summary>E1-b: the assumed army production of this enemy per tick, times 1000, as of the last Advance (Rate of design 2.4).</summary>
		public long RateMilli => rateMilli;

		public bool IsUnlocated(uint id) => unlocated.ContainsKey(id);

		/// <summary>
		/// A mobile combat unit of this enemy is in view this pass. <paramref name="knownToTable"/> is true when the host's Located table already holds the id (an update,
		/// not a first sight). An Unlocated record seen again becomes Located and is counted once. A first sight that is neither in the table nor in the removed-id
		/// filter takes its value out of the latent pool (floor 0; the part the pool did not hold is logged).
		/// </summary>
		public void Sighted(uint id, int value, bool knownToTable)
		{
			if (unlocated.Remove(id))
			{
				Relocated++;
				return;
			}

			if (knownToTable || removedFilter.Contains(id) || value <= 0)
				return;

			var take = (long)value * 1000;
			if (take > unseenMilli)
			{
				UnseenSubtractedBeyondPool += (take - unseenMilli) / 1000;
				unseenMilli = 0;
			}
			else
				unseenMilli -= take;
		}

		/// <summary>
		/// The host's forget step dropped a Located record because its old cell is in view and the unit is not there (R1). With death evidence the record is removed
		/// (the death filter keeps its id); without, the unit is alive as far as the bot knows: it becomes Unlocated at its last sighting tick.
		/// </summary>
		public void LeftSightInView(uint id, int value, int lastSeenTick, bool deathEvidence)
		{
			if (deathEvidence)
			{
				Removed(id, RemovalKind.SeenDying);
				return;
			}

			if (value <= 0)
				return;

			unlocated[id] = new Lost { Value = value, LastSeenTick = lastSeenTick };
		}

		/// <summary>Death evidence (a kill credit, or a death in the team's view at the tick of death), or a removal that is not a death while in view (sold, deployed).</summary>
		public void Removed(uint id, RemovalKind kind)
		{
			unlocated.Remove(id);
			switch (kind)
			{
				case RemovalKind.Kill:
					RemovedByKill++;
					break;
				case RemovalKind.SeenDying:
					RemovedBySeenDying++;
					break;
				case RemovalKind.Timeout:
					RemovedByTimeout++;
					break;
				default:
					RemovedByAge++;
					break;
			}

			// Age and Timeout are not death evidence: the id stays out of the death filter, so the unit counts as new if it is seen again.
			if (kind == RemovalKind.Age || kind == RemovalKind.Timeout)
				return;

			if (removedFilter.Add(id))
			{
				removedOrder.Enqueue(id);
				while (removedOrder.Count > Math.Max(1, settings.RemovedFilterCapacity))
					removedFilter.Remove(removedOrder.Dequeue());
			}
		}

		/// <summary>
		/// E1 F3: the unit is another owner's now. It leaves this enemy's Unlocated set with no removal count and no death-filter entry, and the latent pool is
		/// not touched (the unit was already counted as seen). The host keeps a Located record of it out of the located sum.
		/// </summary>
		public void OwnerChanged(uint id)
		{
			unlocated.Remove(id);
			OwnerChanges++;
		}

		/// <summary>
		/// E1 F2: the bot's own unit killed this unit. <paramref name="leavesPermille"/> is the share of its value that leaves the estimate: 1000 for a kill a team member
		/// saw, the learned est.kill_blind_trust_permille for a blind one. At 1000 this is the plain kill removal (counted, death filter). Below 1000 the kill is counted as
		/// blind, an Unlocated record keeps the rest of its value and ages out by the memory rules, and no death-filter entry is made. A kill of an id this core does not
		/// hold changes only the counters; the latent pool is never touched (addendum 02 N5).
		/// </summary>
		public void KillNoted(uint id, int leavesPermille)
		{
			if (leavesPermille >= 1000)
			{
				Removed(id, RemovalKind.Kill);
				return;
			}

			KillBlind++;
			if (leavesPermille > 0 && unlocated.TryGetValue(id, out var lost))
				lost.Value = (int)((long)lost.Value * (1000 - leavesPermille) / 1000);
		}

		/// <summary>
		/// Age weight of an Unlocated record, per mille (2.3): full up to HoldTicks, then linear down to 0 at MemoryTicks.
		/// </summary>
		public static int WeightPermille(int ageTicks, int holdTicks, int memoryTicks)
		{
			if (ageTicks <= holdTicks)
				return 1000;

			if (ageTicks >= memoryTicks || memoryTicks <= holdTicks)
				return 0;

			return (int)(1000L * (memoryTicks - ageTicks) / (memoryTicks - holdTicks));
		}

		/// <summary>Sum of the Unlocated value x weight / 1000 at <paramref name="tick"/>.</summary>
		public long UnlocatedValue(int tick)
		{
			long total = 0;
			foreach (var record in unlocated.Values)
				total += (long)record.Value * WeightPermille(tick - record.LastSeenTick, settings.HoldTicks, settings.MemoryTicks) / 1000;

			return total;
		}

		/// <summary>EnemyArmy(e) = Located value + Unlocated (weighted) + the latent pool (2.5). The Located sum comes from the host's table.</summary>
		public long EnemyArmy(long locatedValue, int tick) => locatedValue + UnlocatedValue(tick) + Unseen;

		/// <summary>UnlocatedArmy(e) = Unlocated (weighted) + the latent pool.</summary>
		public long UnlocatedArmy(int tick) => UnlocatedValue(tick) + Unseen;

		/// <summary>
		/// One memory pass: expires Unlocated records past the memory time (removed by age), then grows the latent pool by Rate x passTicks, capped at Rate x UnseenCapTicks.
		/// Rate = max(BuildingRate, EconRate) x mirror / 1000 (2.4). The unscouted assumption: while the base core is stale, production buildings, refineries and
		/// harvesters are each max(remembered, own).
		/// </summary>
		public Snapshot Advance(int tick, int passTicks, in Inputs inputs)
		{
			List<uint> expired = null;
			foreach (var pair in unlocated)
				if (tick - pair.Value.LastSeenTick >= settings.MemoryTicks)
				{
					expired ??= new List<uint>();
					expired.Add(pair.Key);
				}

			if (expired != null)
				foreach (var id in expired)
					Removed(id, RemovalKind.Age);

			var p = inputs.RememberedProductionBuildings;
			var refineries = inputs.RememberedRefineries;
			var harvesters = inputs.RememberedHarvesters;
			if (inputs.CoreStale)
			{
				p = Math.Max(p, inputs.OwnProductionBuildings);
				refineries = Math.Max(refineries, inputs.OwnRefineries);
				harvesters = Math.Max(harvesters, inputs.OwnHarvesters);
			}

			productionBuildings = p;
			coreStale = inputs.CoreStale;
			buildingRateMilli = p * Math.Max(0, inputs.OwnRatePerBuildingMilli);

			var income = Math.Max(refineries * Math.Max(0, inputs.IncomePerRefineryMilli),
				harvesters * Math.Max(0, inputs.IncomePerHarvesterMilli) / Math.Max(1, inputs.HarvesterUnit));
			var share = Math.Max(settings.ArmySpendShareFloorPermille, inputs.OwnArmySpendSharePermille);
			econRateMilli = income * share / 1000;

			var mirror = Math.Clamp(settings.EnemyProdMirrorPermille, 400, 3000);
			rateMilli = Math.Max(buildingRateMilli, econRateMilli) * mirror / 1000;

			// rateMilli is credits x 1000 per tick, and the pool is kept in credits x 1000, so growth is rate x ticks with no division.
			unseenMilli += rateMilli * Math.Max(0, passTicks);
			var cap = rateMilli * Math.Max(0, settings.UnseenCapTicks);
			if (unseenMilli > cap)
				unseenMilli = cap;

			return new Snapshot(UnlocatedValue(tick), Unseen, buildingRateMilli, econRateMilli, productionBuildings, coreStale, unlocated.Count);
		}
	}
}
