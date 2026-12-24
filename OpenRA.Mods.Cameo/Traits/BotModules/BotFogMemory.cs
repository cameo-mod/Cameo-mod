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
using System.Linq;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// Coarse spatial value memory over the map: one bucket per region per enemy player.
	/// Values persist while the region is dark and are overwritten when it is observed again
	/// (Fransbot-style "threat map", see docs/design/AI_FRANSBOT_RESEARCH.md §2).
	/// Published read-only on each BotSituation; consumers must not mutate.
	/// <para>
	/// ZG-c: the index space is either the fixed square grid (default, unchanged) or — when
	/// constructed with an <see cref="IBotZoneTopology"/> — that topology's zone ids, so a
	/// "region" becomes one chokepoint-bounded pocket of ground instead of an 8x8 cell block.
	/// <see cref="IndexOf"/> then answers <see cref="IBotZoneTopology.NearestRegionId"/>
	/// (gate/barrier cells fold into the nearest zone; unreachable answers are -1, never
	/// a valid index), <see cref="CenterOf"/> answers the zone's centroid cell, and
	/// adjacency comes from <see cref="NeighborsOf"/> rather than grid coordinates.
	/// </para>
	/// </summary>
	public sealed class RegionMemory
	{
		public sealed class Region
		{
			public int ArmyValue;
			public int DefenceValue;
			public int AntiAirValue;
			public int EconomyValue;

			// IM-1 (§3.3): remembered value of production/tech buildings — the non-economy
			// half of the influence layers' Interest read. Counted once even when a building
			// is both production and tech.
			public int ProductionTechValue;
			public int LastSeenTick;
			public bool EverSeen;

			// CA-2c (§12.6 rule 5): sieges that failed against this region.
			// Stamped per publish from MasterAiBotModule's durable store; the
			// snapshot is rebuilt every pass so the count itself lives there.
			public int FailedSiegeCount;
			public int LastFailedSiegeTick;
		}

		public readonly int CellSize;
		public readonly int Columns;
		public readonly int Rows;
		public readonly CPos Origin;
		readonly Dictionary<OpenRA.Player, Region[]> byEnemy = new();

		// ZG-c zone backing: when set, region indices are the topology's zone ids (positions
		// in IBotZoneTopology.Regions), not grid cells. The grid fields are still computed —
		// consumers must check ZoneBacked before reading geometry off Columns/Rows.
		readonly IBotZoneTopology zones;
		int zoneGeneration;
		CPos[] zoneCenters;

		public RegionMemory(Map map, int cellSize)
			: this(map.AllCells.TopLeft, map.AllCells.BottomRight, cellSize) { }

		/// <summary>Zone-backed memory: region indices are <paramref name="zoneTopology"/>'s region ids.</summary>
		public RegionMemory(Map map, int cellSize, IBotZoneTopology zoneTopology)
			: this(map.AllCells.TopLeft, map.AllCells.BottomRight, cellSize, zoneTopology) { }

		internal RegionMemory(CPos topLeft, CPos bottomRight, int cellSize)
		{
			CellSize = Math.Max(1, cellSize);
			Origin = topLeft;
			Columns = Math.Max(1, (bottomRight.X - Origin.X) / CellSize + 1);
			Rows = Math.Max(1, (bottomRight.Y - Origin.Y) / CellSize + 1);
		}

		internal RegionMemory(CPos topLeft, CPos bottomRight, int cellSize, IBotZoneTopology zoneTopology)
			: this(topLeft, bottomRight, cellSize)
		{
			zones = zoneTopology;
			zoneGeneration = zoneTopology?.Generation ?? -1;
		}

		/// <summary>
		/// True when region indices are a zone topology's region ids rather than grid cells.
		/// Anything else keyed by region id (the per-enemy arrays here, a caller's own caches)
		/// belongs to one (<see cref="ZoneBacked"/>, <see cref="Generation"/>) pair and must be
		/// dropped when that pair moves.
		/// </summary>
		public bool ZoneBacked => zones != null;

		/// <summary>The zone topology object this memory answers in (null on the grid): part of the key of a shared roll-up, because two bots hold two topology objects with their own counters.</summary>
		internal object ZoneSource => zones;

		/// <summary>
		/// The generation of the index space this memory currently answers in: the zone
		/// topology's adopted generation, constant 0 on the grid. A bridge re-cut bumps it —
		/// nothing says zone id 4 is the same ground it was.
		/// </summary>
		public int Generation
		{
			get
			{
				if (zones == null)
					return 0;

				SyncZoneGeneration();
				return zoneGeneration;
			}
		}

		public int CellCount
		{
			get
			{
				if (zones == null)
					return Columns * Rows;

				SyncZoneGeneration();
				return zones.Regions.Count;
			}
		}

		public IReadOnlyDictionary<OpenRA.Player, Region[]> ByEnemy
		{
			get
			{
				SyncZoneGeneration();
				return byEnemy;
			}
		}

		public int IndexOf(CPos cell)
		{
			if (zones != null)
			{
				SyncZoneGeneration();

				// Zone ids only exist on passable ground: a cell on a gate corridor, a ramp
				// barrier or a wall folds into the nearest region a few cells out, so threat
				// sitting on a chokepoint still lands in a region's memory instead of dropping
				// out of the index space. -1 means nothing was in reach at all (deep water,
				// off-map) — callers must treat it as "no region", not index with it.
				return zones.NearestRegionId(cell);
			}

			var col = Math.Clamp((cell.X - Origin.X) / CellSize, 0, Columns - 1);
			var row = Math.Clamp((cell.Y - Origin.Y) / CellSize, 0, Rows - 1);
			return row * Columns + col;
		}

		public CPos CenterOf(int index)
		{
			if (zones != null)
			{
				SyncZoneGeneration();
				var centers = zoneCenters ??= ZoneCenters();
				return index >= 0 && index < centers.Length ? centers[index] : Origin;
			}

			var row = index / Columns;
			var col = index - row * Columns;
			return new CPos(Origin.X + col * CellSize + CellSize / 2, Origin.Y + row * CellSize + CellSize / 2);
		}

		/// <summary>
		/// Region indices a path may step to from <paramref name="index"/>: the zone's
		/// <see cref="Zone.AdjacentRegionIds"/> when zone-backed, the 4-connected grid
		/// neighbours otherwise (in the same left/right/up/down order the router's old
		/// inline loop used). This is the adjacency-as-data seam: consumers walking
		/// region-to-region read it instead of re-deriving neighbours from grid coordinates.
		/// </summary>
		public IReadOnlyList<int> NeighborsOf(int index)
		{
			if (zones != null)
			{
				SyncZoneGeneration();
				var list = zones.Regions;
				return index >= 0 && index < list.Count ? list[index].AdjacentRegionIds : Array.Empty<int>();
			}

			var row = index / Columns;
			var col = index - row * Columns;
			var neighbors = new List<int>(4);
			if (col > 0)
				neighbors.Add(index - 1);
			if (col < Columns - 1)
				neighbors.Add(index + 1);
			if (row > 0)
				neighbors.Add(index - Columns);
			if (row < Rows - 1)
				neighbors.Add(index + Columns);
			return neighbors;
		}

		internal void SetRegions(OpenRA.Player enemy, Region[] regions)
		{
			SyncZoneGeneration();
			byEnemy[enemy] = regions;
		}

		public int KnownRegionCount(OpenRA.Player enemy)
		{
			SyncZoneGeneration();
			return byEnemy.TryGetValue(enemy, out var regions) ? CountKnown(regions) : 0;
		}

		internal static int CountKnown(Region[] regions)
		{
			var count = 0;
			foreach (var region in regions)
				if (region != null && region.EverSeen)
					count++;
			return count;
		}

		// A bridge re-cut re-shuffles every zone id, so per-zone memory built against the old
		// cut must not alias onto the new ground: the per-enemy arrays and cached centres are
		// dropped wholesale, and SetRegions re-derives them from remembered actors on the next
		// snapshot anyway. (A zone that no longer exists simply loses its remembered values —
		// honest fog semantics, not a salvage job.) Grid-backed memories never reach here.
		void SyncZoneGeneration()
		{
			if (zones == null || zones.Generation == zoneGeneration)
				return;

			zoneGeneration = zones.Generation;
			zoneCenters = null;
			byEnemy.Clear();
		}

		// The representative cell of every zone — the member nearest its geometric centre —
		// so a waypoint or visibility probe lands on real ground of that zone rather than a
		// bounding-box middle that can sit on water or a cliff.
		CPos[] ZoneCenters()
		{
			var list = zones.Regions;
			var centers = new CPos[list.Count];
			for (var i = 0; i < list.Count; i++)
				centers[i] = list[i].Cells.Length > 0 ? TacticalMapBotModule.Centroid(list[i].Cells) : Origin;
			return centers;
		}
	}

	/// <summary>
	/// One remembered enemy actor: position, value and the classification the profile needs,
	/// captured at the last sighting. Stored per ActorID so a unit seen somewhere new moves
	/// its value instead of counting twice.
	/// </summary>
	internal sealed class ObservedActor
	{
		// Share only the apparent rules type within this viewer's memory.
		internal sealed class Appearance
		{
			internal readonly FogStyleActor Value;
			internal readonly bool Stamped;

			internal Appearance(FogStyleActor value, bool stamped = false)
			{
				Value = value;
				Stamped = stamped;
			}
		}

		internal Appearance StyleTemplate;
		internal FogStyleActor? StyleAppearance
		{
			get
			{
				if (StyleTemplate == null)
					return null;

				var shown = StyleTemplate.Value;
				if (!StyleTemplate.Stamped)
				{
					shown.ActorId = ActorID;
					shown.Cell = Location;
					shown.LastSeenTick = LastSeenTick;
				}

				return shown;
			}

			set => StyleTemplate = value.HasValue ? new Appearance(value.Value, true) : null;
		}
		// The type, for consumers that reason per unit type (adaptive counter-production).
		public ActorInfo Info;
		public uint ActorID;
		public CPos Location;
		public int LastSeenTick;

		// OBSERVATION-GAP P0 (DELTA_01 C5, DELTA_03 N2): the tick this id entered the table. Observe builds a new record on every sighting, so the
		// first-seen tick is carried over from the record it replaces (CarriedFirstSeenTick); a forgotten record starts fresh when seen again.
		public int FirstSeenTick;
		public int Value;
		public bool Building;
		public bool BaseBuilding;
		public bool Combat;
		public bool Defence;
		public bool Tech;
		public bool Production;
		public bool Refinery;
		public bool Harvester;

		// ALLIN-TRIGGER-01: a mobile deployer that is no fighter, harvester or aircraft (an MCV-like unit: the enemy can rebuild its yard with it).
		public bool Mcv;
		public bool Cloaked;
		public bool Aircraft;

		// S2 (FINDINGS_2026-10-12): a building whose ProductionInfo feeds a queue an
		// aircraft declares — the air-capability intel that ungates dedicated AA before
		// the first aircraft is ever launched.
		public bool ProducesAircraft;
		public bool AntiAir;
		public bool Infantry;
		public bool Vehicle;
		public bool Naval;

		// CN3: the actor carries an enabled-by-default DetectCloaked — the
		// stealth doctrine's remembered detector coverage. DetectorRangeCells is
		// the observed type's longest such range in cells (public ruleset data
		// for a seen type — fog-honest).
		public bool Detector;
		public int DetectorRangeCells;
	}

	/// <summary>
	/// The bot player's fogged picture of the enemy: a per-enemy last-seen table fed only by
	/// what the player can actually see (live actors passing CanBeViewedByPlayer, plus the
	/// engine's FrozenActorLayer which already remembers fogged buildings).
	/// Unsynced; read and written only from IBotTick.
	/// </summary>
	internal sealed partial class BotFogMemory
	{
		static readonly BitSet<TargetableType> AirTargetTypes = new("Air");

		readonly OpenRA.Player viewer;
		readonly MasterAiBotModuleInfo info;
		readonly Dictionary<OpenRA.Player, Dictionary<uint, ObservedActor>> tables = new();

		// PERF-F2a: the ActorInfo-static part of Classify, once per type. Rules are immutable during a game and `info` is fixed
		// for this memory, so the cached record is what Classify would compute again on every sighting.
		readonly Dictionary<ActorInfo, StaticClass> staticClasses = new();
		AblationLatch ablateClassifyCache;
		AblationLatch ablateFrozenSnapshot;
		AblationLatch ablateFrozenSkip;
		ObservedStyleBotModule styleObserver;
		bool styleObserverResolved;
		readonly Dictionary<ActorInfo, ObservedActor.Appearance> styleTypes = new();

		sealed class StaticClass
		{
			public ObservedActor Template;
			public bool HasAttack;
		}

		public BotFogMemory(OpenRA.Player viewer, MasterAiBotModuleInfo info)
		{
			this.viewer = viewer;
			this.info = info;
		}

		/// <summary>
		/// Refresh the enemy's table from the actors of theirs visible this tick and the
		/// frozen-actor layer, then forget anything contradicted by current visibility
		/// (a remembered cell now visible without the actor) or the unit timeout.
		/// Returns the number of enemy harvesters visible right now.
		/// </summary>
		public int Observe(OpenRA.Player enemy, IEnumerable<Actor> enemyActors, int tick, FrozenSnapshot frozenSnapshot = null)
		{
			if (TeamMemoryOn && ObserveByTeam(enemy, out var teamHarvesters))
				return teamHarvesters;

			ownTableVersion++; // the own walk writes the own table (key of the harvester view)
			if (!styleObserverResolved)
			{
				styleObserver = viewer.PlayerActor.TraitOrDefault<ObservedStyleBotModule>();
				styleObserverResolved = true;
			}
			var recordStyle = styleObserver?.CollectAppearance == true;
			var table = Table(enemy);
			var visibleIds = new HashSet<uint>();
			var visibleHarvesters = 0;
			var estimate = EstimatePassBegin(enemy);
			foreach (var actor in enemyActors)
			{
				if (!actor.Info.HasTraitInfo<IOccupySpaceInfo>() || !actor.CanBeViewedByPlayer(viewer))
					continue;

				visibleIds.Add(actor.ActorID);
				var record = ClassifyObserved(actor.Info, actor.ActorID, actor.Location, actor.GetEnabledTargetTypes(), tick);
				record.Cloaked = actor.Info.HasTraitInfo<CloakInfo>();
				if (recordStyle)
				{
					var apparent = styleObserver.ApparentInfo(actor, enemy);
					if (apparent != null)
					{
						record.StyleTemplate = AppearanceOf(apparent);
					}
				}
				record.FirstSeenTick = CarriedFirstSeenTick(table, actor.ActorID, tick);
				if (estimate != null)
					EstimateSighted(estimate, record, table.ContainsKey(actor.ActorID), true, tick);
				table[actor.ActorID] = record;
				if (record.Harvester)
					visibleHarvesters++;
			}

			var frozen = viewer.FrozenActorLayer;
			if (frozen != null)
			{
				// PERF-F2b: the snapshot lists, per owner, exactly the actors the full walk yields for that owner, in walk order.
				var skipFrozen = info.SkipHiddenShroudedFrozen && !ablateFrozenSkip.Off(viewer, AblationIds.FogFrozenSkip);
				IEnumerable<FrozenActor> frozenActors = frozenSnapshot != null && frozenSnapshot.Serves(viewer)
					? frozenSnapshot.Of(enemy)
					: frozen.FrozenActorsInRegion(viewer.World.Map.AllCells);
				foreach (var fa in frozenActors)
				{
					if (!fa.IsValid || fa.Owner != enemy || table.ContainsKey(fa.ID))
						continue;

					if (FrozenUnrememberable(fa.Hidden, fa.Shrouded, skipFrozen))
						continue;

					var record = ClassifyObserved(fa.Info, fa.ID, viewer.World.Map.CellContaining(fa.CenterPosition), fa.TargetTypes, tick);
					record.Cloaked = fa.Info.HasTraitInfo<CloakInfo>();
					if (recordStyle && !fa.Hidden && !fa.Shrouded && styleObserver.ApparentInfo(fa, enemy) is ActorInfo apparent)
						record.StyleTemplate = AppearanceOf(apparent);
					// R_OBS_GAP_01 N1: the loop skips ids already in the table, so a frozen record is always a first sight.
					record.FirstSeenTick = tick;
					if (estimate != null)
						EstimateSighted(estimate, record, false, false, tick);
					table[fa.ID] = record;
				}
			}

			ForgetUnseen(table, visibleIds, viewer.Shroud.IsVisible, tick, info.ObservationTimeoutTicks,
				estimate == null ? null : (record, inView) => EstimateForgotten(estimate, record, inView));
#if CAMEO_DEV_LOGGING
			VerifyAgainstTeam(enemy);
#endif
			return visibleHarvesters;
		}

		/// <summary>The forget step of Observe, pure over the table (R_OBS_GAP_01 C4): a record not in view this pass is dropped when its cell is in the
		/// viewer's sight (it is not there any more) or, for a non-building, when it was last seen more than <paramref name="timeoutTicks"/> ago. A forgotten
		/// id seen again is a new record (CarriedFirstSeenTick starts it at that tick).</summary>
		internal static void ForgetUnseen(Dictionary<uint, ObservedActor> table, HashSet<uint> visibleIds, Func<CPos, bool> cellVisible, int tick, int timeoutTicks) =>
			ForgetUnseen(table, visibleIds, cellVisible, tick, timeoutTicks, null);

		/// <summary>The same forget step, reporting each dropped record to <paramref name="onForgotten"/> (record, its cell was in view) just before it leaves the table; the callback must not touch the table.
		/// BOT_ARMY_ESTIMATE E0 (shadow): the estimate learns here that a unit's old cell was seen empty. A null callback is exactly the step above.</summary>
		internal static void ForgetUnseen(Dictionary<uint, ObservedActor> table, HashSet<uint> visibleIds, Func<CPos, bool> cellVisible, int tick, int timeoutTicks,
			Action<ObservedActor, bool> onForgotten)
		{
			List<(uint Id, bool InView)> forgotten = null;
			foreach (var pair in table)
			{
				if (visibleIds.Contains(pair.Key))
					continue;

				var record = pair.Value;
				var inView = cellVisible(record.Location);
				if (inView ||
					(!record.Building && tick - record.LastSeenTick > timeoutTicks))
				{
					forgotten ??= new List<(uint Id, bool InView)>();
					forgotten.Add((pair.Key, inView));
				}
			}

			if (forgotten == null)
				return;

			foreach (var (id, inView) in forgotten)
			{
				if (onForgotten != null && table.TryGetValue(id, out var record))
					onForgotten(record, inView);

				table.Remove(id);
			}
		}

		/// <summary>FOG-FROZEN-01 (pure): true when a frozen actor must not be remembered. Hidden (a visibility modifier hides the
		/// backing actor) and Shrouded (no footprint cell explored yet) are skipped while the switch is on; off = the old walk.</summary>
		public static bool FrozenUnrememberable(bool hidden, bool shrouded, bool skipHiddenShrouded) =>
			skipHiddenShrouded && (hidden || shrouded);

		/// <summary>OBSERVATION-GAP P0 (DELTA_01 C5; DELTA_03 N2 down signal): the first-seen tick of a record about to replace table[id]. A record already
		/// in the table keeps its first-seen tick (a later sighting is an update, not a first sight); an id not in the table (new, or forgotten and seen
		/// again) starts at <paramref name="tick"/>. Pure lookup, one int per record.</summary>
		internal static int CarriedFirstSeenTick(Dictionary<uint, ObservedActor> table, uint id, int tick) =>
			table.TryGetValue(id, out var old) ? old.FirstSeenTick : tick;

		ObservedActor.Appearance AppearanceOf(ActorInfo apparent)
		{
			if (!styleTypes.TryGetValue(apparent, out var cached))
			{
				cached = new ObservedActor.Appearance(StyleAppearance(apparent));
				styleTypes.Add(apparent, cached);
			}

			return cached;
		}

		FogStyleActor StyleAppearance(ActorInfo apparent)
		{
			var types = default(BitSet<TargetableType>);
			foreach (var targetable in apparent.TraitInfos<ITargetableInfo>())
				types = types.Union(targetable.GetTargetTypes());

			var shown = ClassifyObserved(apparent, 0, default, types, 0);

			// B4-C2: the apparent type's own cloak, never the true actor's (the record's Cloaked above is the true type and is not read here).
			shown.Cloaked = apparent.HasTraitInfo<CloakInfo>();
			var template = FogStyleAdapter.Project(shown);
			return template;
		}

		/// <summary>One read of the frozen-actor layer for a whole rebuild, split by owner (PERF-F2b). Null when the switch is off or
		/// the viewer has no layer, so Observe falls back to its own walk.</summary>
		public FrozenSnapshot SnapshotFrozen(ICollection<OpenRA.Player> enemies)
		{
			if (TeamServes(enemies))
				return null;

			// One walk per enemy is the old cost: the snapshot only pays off from two enemies up (1v1 keeps the single walk).
			var frozen = viewer.FrozenActorLayer;
			if (frozen == null || enemies == null || enemies.Count < 2 || !info.UseSharedFrozenSnapshot
				|| ablateFrozenSnapshot.Off(viewer, AblationIds.FogFrozenSnapshot))
				return null;

			var skipFrozen = info.SkipHiddenShroudedFrozen && !ablateFrozenSkip.Off(viewer, AblationIds.FogFrozenSkip);
			var byOwner = new Dictionary<OpenRA.Player, List<FrozenActor>>();
			foreach (var fa in frozen.FrozenActorsInRegion(viewer.World.Map.AllCells))
			{
				if (!fa.IsValid)
					continue;

				if (FrozenUnrememberable(fa.Hidden, fa.Shrouded, skipFrozen))
					continue;

				var owner = fa.Owner;
				if (owner == null || !enemies.Contains(owner))
					continue;

				if (!byOwner.TryGetValue(owner, out var list))
					byOwner[owner] = list = new List<FrozenActor>();

				list.Add(fa);
			}

			return new FrozenSnapshot(viewer, byOwner);
		}

		internal sealed class FrozenSnapshot
		{
			static readonly IReadOnlyList<FrozenActor> None = Array.Empty<FrozenActor>();
			readonly OpenRA.Player viewer;
			readonly Dictionary<OpenRA.Player, List<FrozenActor>> byOwner;

			internal FrozenSnapshot(OpenRA.Player viewer, Dictionary<OpenRA.Player, List<FrozenActor>> byOwner)
			{
				this.viewer = viewer;
				this.byOwner = byOwner;
			}

			internal bool Serves(OpenRA.Player player) => viewer == player;

			internal IReadOnlyList<FrozenActor> Of(OpenRA.Player owner) => byOwner.TryGetValue(owner, out var list) ? list : None;
		}

		public IReadOnlyCollection<ObservedActor> Remembered(OpenRA.Player enemy)
		{
			if (TeamReads(enemy))
				return team.Remembered(enemy);

			return Table(enemy).Values;
		}

		// CN3: the remembered DetectCloaked carriers across every enemy table,
		// aged by their last sighting — the detector coverage the stealth squads
		// route around. `Enemy` is the table's owner. Sightings older than
		// maxAgeTicks are treated as gone; empty means none observed, never
		// "no detectors exist".
		internal IEnumerable<BotKnownDetector> KnownDetectors(int maxAgeTicks)
		{
			var tick = viewer.World.WorldTick;
			foreach (var (enemy, table) in tables)
			{
				// An enemy the team board covers is read from the team table below (one source per enemy, never both).
				if (TeamReads(enemy))
					continue;

				foreach (var seen in table.Values)
					if (seen.Detector && seen.DetectorRangeCells > 0 && tick - seen.LastSeenTick <= maxAgeTicks)
						yield return new BotKnownDetector(seen.Location, seen.DetectorRangeCells, seen.LastSeenTick, enemy);
			}

			if (teamServing && TeamMemoryOn)
				foreach (var detector in team.KnownDetectors(maxAgeTicks))
					yield return detector;
		}

		Dictionary<uint, ObservedActor> Table(OpenRA.Player enemy)
		{
			if (!tables.TryGetValue(enemy, out var table))
				tables[enemy] = table = new Dictionary<uint, ObservedActor>();
			return table;
		}

		// ALLIN-TRIGGER-01 (Opus ruling 2026-11-25, no heuristic): a unit is an MCV when its Transforms.IntoActor resolves to an actor with the construction-yard (BaseBuilding)
		// trait. Resolved once per actor type against the map rules and cached.
		readonly Dictionary<ActorInfo, bool> mcvTypes = new();

		bool IsMcvType(ActorInfo actorInfo)
		{
			if (mcvTypes.TryGetValue(actorInfo, out var known))
				return known;

			var transforms = actorInfo.TraitInfoOrDefault<TransformsInfo>();
			var mcv = transforms?.IntoActor != null && !actorInfo.HasTraitInfo<BuildingInfo>()
				&& viewer.World.Map.Rules.Actors.TryGetValue(transforms.IntoActor, out var into) && into.HasTraitInfo<BaseBuildingInfo>();
			mcvTypes[actorInfo] = mcv;
			return mcv;
		}

		// Classify with the ActorInfo-static part served from the per-type cache (PERF-F2a). The fields that read the sighting's
		// target types (Defence, Infantry, Vehicle, Naval) and the sighting itself (ID, location, tick) are set per call, with the
		// same expressions Classify uses. Switch off: the plain Classify.
		internal ObservedActor ClassifyObserved(ActorInfo actorInfo, uint actorID, CPos location, BitSet<TargetableType> targetTypes, int tick)
		{
			if (!info.UseFogClassifyCache || ablateClassifyCache.Off(viewer, AblationIds.FogClassifyCache))
			{
				var plain = Classify(actorInfo, actorID, location, targetTypes, tick, info);
				plain.Mcv = IsMcvType(actorInfo);
				return plain;
			}

			if (!staticClasses.TryGetValue(actorInfo, out var cached))
			{
				var template = Classify(actorInfo, 0, default, default, 0, info);
				template.Mcv = IsMcvType(actorInfo);
				cached = new StaticClass { Template = template, HasAttack = actorInfo.HasTraitInfo<AttackBaseInfo>() };
				staticClasses[actorInfo] = cached;
			}

			var t = cached.Template;
			return new ObservedActor
			{
				Info = actorInfo,
				ActorID = actorID,
				Location = location,
				LastSeenTick = tick,
				Value = t.Value,
				Building = t.Building,
				BaseBuilding = t.BaseBuilding,
				Combat = t.Combat,
				Defence = BotDefenceTest.IsStaticDefence(t.Building, cached.HasAttack, targetTypes.Overlaps(info.DefenceTargetTypes)),
				Tech = t.Tech,
				Production = t.Production,
				Refinery = t.Refinery,
				Harvester = t.Harvester,
				Mcv = t.Mcv,
				Aircraft = t.Aircraft,
				ProducesAircraft = t.ProducesAircraft,
				AntiAir = t.AntiAir,
				Infantry = targetTypes.Overlaps(info.InfantryTargetTypes),
				Vehicle = targetTypes.Overlaps(info.VehicleTargetTypes),
				Naval = targetTypes.Overlaps(info.NavalTargetTypes),
				Detector = t.Detector,
				DetectorRangeCells = t.DetectorRangeCells
			};
		}

		internal static ObservedActor Classify(ActorInfo actorInfo, uint actorID, CPos location,
			BitSet<TargetableType> targetTypes, int tick, MasterAiBotModuleInfo info)
		{
			var building = actorInfo.HasTraitInfo<BuildingInfo>();
			var hasAttack = actorInfo.HasTraitInfo<AttackBaseInfo>();

			// Only traits enabled by default count: a condition-gated detector
			// (RequiresCondition unmet at rules load) may never come online, and
			// the memory cannot observe condition state through fog anyway.
			var detectorRanges = actorInfo.TraitInfos<DetectCloakedInfo>()
				.Where(t => t.EnabledByDefault)
				.Select(t => (t.Range.Length + 1023) / 1024)
				.ToList();
			return new ObservedActor
			{
				Info = actorInfo,
				ActorID = actorID,
				Location = location,
				LastSeenTick = tick,
				Value = ObservedValue(actorInfo.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0, building && hasAttack,
					actorInfo.TraitInfoOrDefault<GarrisonableInfo>()?.MaxWeight ?? 0, info.GarrisonOccupantValue),
				Building = building,
				BaseBuilding = building && actorInfo.HasTraitInfo<BaseBuildingInfo>(),
				Combat = hasAttack && !building && !actorInfo.HasTraitInfo<HarvesterInfo>(),
				Defence = BotDefenceTest.IsStaticDefence(building, hasAttack, targetTypes.Overlaps(info.DefenceTargetTypes)),
				Tech = building && actorInfo.HasTraitInfo<ProvidesPrerequisiteInfo>(),
				Production = building && actorInfo.HasTraitInfo<ProductionInfo>(),
				Refinery = building && actorInfo.HasTraitInfo<RefineryInfo>(),
				Harvester = actorInfo.HasTraitInfo<HarvesterInfo>(),
				Aircraft = actorInfo.HasTraitInfo<AircraftInfo>(),
				ProducesAircraft = building && actorInfo.TraitInfos<ProductionInfo>()
					.SelectMany(p => p.Produces).Any(info.AircraftQueueNames.Contains),
				AntiAir = HasAntiAirWeapon(actorInfo),
				Infantry = targetTypes.Overlaps(info.InfantryTargetTypes),
				Vehicle = targetTypes.Overlaps(info.VehicleTargetTypes),
				Naval = targetTypes.Overlaps(info.NavalTargetTypes),
				Detector = detectorRanges.Count > 0,
				DetectorRangeCells = detectorRanges.Count > 0 ? detectorRanges.Max() : 0
			};
		}

		// AI_ARCHITECTURE §12.12: an enemy-held garrisonable building is occupied (ChangeOwnerOnGarrisoner), and the
		// civilian houses carry no Valued cost, so pricing them by their own cost made a garrison worth 0 to the risk
		// gate and infantry were fed into it one by one. Price the garrison instead: the building's capacity times a
		// rules constant, never the real passenger list, which the observer cannot see.
		internal static int ObservedValue(int valuedCost, bool armedBuilding, int garrisonMaxWeight, int occupantValue)
		{
			if (valuedCost > 0 || !armedBuilding || garrisonMaxWeight <= 0 || occupantValue <= 0)
				return valuedCost;

			return garrisonMaxWeight * occupantValue;
		}

		static bool HasAntiAirWeapon(ActorInfo actorInfo)
		{
			foreach (var armament in actorInfo.TraitInfos<ArmamentInfo>())
				if (armament.WeaponInfo != null && armament.WeaponInfo.IsValidTarget(AirTargetTypes))
					return true;
			return false;
		}
	}
}
