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
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 5, slice 1 (row bwm_team_memory): one enemy memory per shared-vision team. The members are the registered bots of one TeamBrain team, in the order of the
	/// world's player list (the member index; the lowest living index is the writer). A pass records, for every enemy the whole living team is at war with, the actors the step 4 visible
	/// set lists (see <see cref="TeamVisibleBoard"/>: an actor at least one living member can view) plus each living member's FrozenActorLayer, then forgets with the BotFogMemory rule
	/// (<see cref="TeamMemoryCore{TRecord}"/>), a cell counting as seen again when ANY living member sees it. The pass is idempotent per world tick: whichever member's Rebuild asks first
	/// runs it, so the result never depends on bot tick order. Unsynced like every bot module (read and written only from bot ticks).
	///
	/// Rules (brief 01, S23 item 5 style):
	/// (a) Fog honesty. The writer walks no world actor list: live records come only from the step 4 list, remembered ones only from a living member's frozen layer with today's Hidden/Shrouded skip.
	///     It is the ONLY place that reads a FrozenActorLayer for the team memory.
	/// (b) A pass is all or nothing. It publishes a complete table or it is declined for the tick (over <see cref="PassBudget"/> work units, the step 4 board not serving, a living member that is not
	///     on the step 4 board, or no living member), and a declined member Rebuild keeps the old per-bot path. A table is never half written: nothing is stored before the budget check passed.
	/// (c) Declared deviations: a team record may hold a sighting made by an ally that this bot cannot make itself (that is what shared vision is), and a record the bot would still remember can be
	///     forgotten because an ally sees its cell empty (the team's forget rule). The DEV verify classifies both.
	/// (d) Style hooks: ApparentInfo is called once per observation, by the writer's own fog memory, on the record it builds.
	/// </summary>
	internal sealed class TeamMemoryBoard
	{
		/// <summary>The most work units one pass may do (step 4 list entries plus frozen entries walked over all living members). A perf budget, not a behaviour number. More = declined for the tick.</summary>
		public const int PassBudget = 24000;

		/// <summary>The pass budget rule (pure): the work of a pass must not exceed <see cref="PassBudget"/>.</summary>
		internal static bool WithinBudget(long work) => work <= PassBudget;

		/// <summary>One bot's handle on the board. All reads of the bot go through it.</summary>
		public sealed class Member
		{
			readonly TeamMemoryBoard board;

			internal Member(TeamMemoryBoard board, OpenRA.Player player, int playerIndex, BotFogMemory fog)
			{
				this.board = board;
				Player = player;
				PlayerIndex = playerIndex;
				Fog = fog;
			}

			public OpenRA.Player Player { get; }

			/// <summary>The member's place in the world's player list: the order of writer hand-over.</summary>
			public int PlayerIndex { get; }

			internal BotFogMemory Fog { get; }

			/// <summary>The member's place in the board's member list (a stable index while no one joins: all joins happen at world load).</summary>
			internal int Slot { get; set; }

			internal IBotTeamObservation Observation { get; set; }

			/// <summary>The world tick this member's frozen layer was last walked for the board (-1 = never): one walk per member per tick, none for a member that never asks.</summary>
			internal int FrozenWalkedTick { get; set; } = -1;

			/// <summary>Completes the pass for this world tick (once per tick, whichever member asks first). True = published this tick.</summary>
			public bool Serve() => board.Serve(Player.World, this);

			public bool Covers(OpenRA.Player enemy) => board.Covers(enemy);

			public IReadOnlyCollection<ObservedActor> Remembered(OpenRA.Player enemy) => board.Remembered(enemy);

			/// <summary>The team table of an enemy whether or not the board covers it now (the last state of its table): the hand-over to the own walk (F2-b).</summary>
			public IReadOnlyCollection<ObservedActor> RememberedRaw(OpenRA.Player enemy) => board.RememberedRaw(enemy);

			/// <summary>ESTIMATE_FROM_TEAM_01, as of the last pass: the raw table of an enemy (as RememberedRaw), whether it holds an id, whether the id was seen live, whether a dropped id was seen empty.</summary>
			public int RawOwner(OpenRA.Player enemy) => TeamMemoryBoard.RawOwner(enemy);
			public bool Holds(int owner, uint id) => board.Holds(owner, id);
			public bool SeenLive(int owner, uint id) => board.SeenLive(owner, id);
			public bool ForgottenInView(uint id) => board.ForgottenInView(id);

			/// <summary>The enemy harvesters this member views right now, as of the last pass (what BotFogMemory.Observe returned for the bot).</summary>
			public int VisibleHarvesters(OpenRA.Player enemy) => board.VisibleHarvesters(enemy, Slot);

			public IEnumerable<BotKnownDetector> KnownDetectors(int maxAgeTicks) => board.KnownDetectors(Player.World, maxAgeTicks);

			/// <summary>BWM step 5 slice 2: the team's region roll-up for the enemy in the index space of <paramref name="space"/> (shared array, one per pass and space; null when the board does not serve the enemy this tick).</summary>
			public RegionMemory.Region[] RegionsFor(OpenRA.Player enemy, RegionMemory space, int tick) => board.RegionsFor(enemy, space, tick);

			internal bool SeesBoth(Actor passenger, Actor carrier) =>
				board.living.Any(observer => BotFogMemory.AaNeedSees(observer.Player, passenger)
					&& BotFogMemory.AaNeedSees(observer.Player, carrier));

			public int Generation => board.Generation;

			public bool TryGet(uint actorId, out ObservedActor record) => board.TryGet(actorId, out record);

#if CAMEO_DEV_LOGGING
			internal void CompareWith(OpenRA.Player enemy, Dictionary<uint, ObservedActor> own) => board.CompareWith(Player.World, enemy, own);
#endif
		}

		static readonly IReadOnlyCollection<ObservedActor> None = Array.Empty<ObservedActor>();

		readonly List<Member> members = new();
		readonly List<Member> living = new();
		readonly List<bool> alive = new();
		readonly TeamMemoryCore<ObservedActor> core = new(r => r.Location, r => r.Building, r => r.LastSeenTick, r => r.FirstSeenTick);
		readonly List<(int Owner, FrozenActor Frozen)> frozenScratch = new();
		readonly Func<CPos, bool> anyMemberSees;
		BotFogMemory writerFog;

		// owner -> core table key (the owner's place in world.Players). Looked up, never iterated: KnownDetectors walks world.Players in index order.
		Dictionary<OpenRA.Player, int> covered = new();
		Dictionary<OpenRA.Player, int> nextCovered = new();
		// The same enemies in player-list order, built by the writer in its index loop. CoveredEnemies reads this list, so the map above is never enumerated.
		List<OpenRA.Player> coveredList = new();
		List<OpenRA.Player> nextCoveredList = new();
		int declinedTick = -1;

#if CAMEO_DEV_LOGGING
		int declinedPasses;
		int frozenWalks, passes, topUps;
		int lastTotalsLogTick = -600;
		int lastDeclineLogTick = -250; // not int.MinValue: tick - int.MinValue overflows negative and the first line would never print
		int lastVerifyLogTick = -250;
		int verifyCompared, verifyMissingExplained, verifyMissing, verifyExtraLive, verifyExtraFrozen, verifyExtraCarried, verifyExtraUnexplained, verifyLines;
		long proofWorkMax, proofUsMax, proofTopWorkMax, proofTopUsMax, proofLive, proofFrozen;
		int proofChecked, proofNoSight, proofTopDeclined;
		uint proofLastMiss;
#endif

		public TeamMemoryBoard()
		{
			anyMemberSees = AnyMemberSees;
		}

		public int Tick => core.Tick;

		/// <summary>Why the last declined pass was declined (budget, visible set not serving, team gone); null before the first decline.</summary>
		public string DeclinedWhy { get; private set; }

		public int Generation => core.Generation;

		public IReadOnlyList<Member> Members => members;

		/// <summary>Joins the board (once per bot, at world load); members are kept in player-list order. Joining again returns the same handle.</summary>
		public Member Join(OpenRA.Player player, BotFogMemory fog)
		{
			foreach (var known in members)
				if (known.Player == player)
					return known;

			var member = new Member(this, player, Array.IndexOf(player.World.Players, player), fog);
			var at = 0;
			while (at < members.Count && members[at].PlayerIndex < member.PlayerIndex)
				at++;

			members.Insert(at, member);
			for (var i = 0; i < members.Count; i++)
				members[i].Slot = i;

			return member;
		}

		/// <summary>True when the board records this enemy: every living member is at war with it. Another enemy keeps the old per-bot memory.</summary>
		public bool Covers(OpenRA.Player enemy) => enemy != null && covered.ContainsKey(enemy);
		public IEnumerable<OpenRA.Player> CoveredEnemies => coveredList;

		public IReadOnlyCollection<ObservedActor> Remembered(OpenRA.Player enemy) =>
			enemy != null && covered.TryGetValue(enemy, out var owner) ? core.Remembered(owner) : None;

		public IReadOnlyCollection<ObservedActor> RememberedRaw(OpenRA.Player enemy)
		{
			if (enemy == null)
				return None;

			return core.Remembered(Array.IndexOf(enemy.World.Players, enemy));
		}

		// ESTIMATE_FROM_TEAM_01: what the per-bot estimate feed reads next to RememberedRaw. Lookups only, by the raw table index, so the feed resolves the enemy once.
		static int RawOwner(OpenRA.Player enemy) => enemy == null ? -1 : Array.IndexOf(enemy.World.Players, enemy);
		bool Holds(int owner, uint id) => core.Contains(owner, id);
		bool SeenLive(int owner, uint id) => core.SeenNow(owner, id);
		bool ForgottenInView(uint id) => core.ForgottenInView(id);

		readonly Dictionary<OpenRA.Player, RegionRollupCache> regionCache = new();

#if CAMEO_DEV_LOGGING
		int RegionRollupsBuilt()
		{
			var n = 0;
			foreach (var c in regionCache.Values)
				n += c.Built;

			return n;
		}

		int RegionRollupsShared()
		{
			var n = 0;
			foreach (var c in regionCache.Values)
				n += c.Shared;

			return n;
		}
#endif

		// The roll-up of one covered enemy over the team table, as of the last pass. Cached per (pass generation, index space): members that ask for the same pass and space share one roll-up, the
		// index space is part of the key because a zone re-cut or a backing switch changes it. A region centre counts as seen when ANY living member sees it (the team's forget rule).
		RegionMemory.Region[] RegionsFor(OpenRA.Player enemy, RegionMemory space, int tick)
		{
			if (enemy == null || core.Tick != tick || !covered.TryGetValue(enemy, out var owner))
				return null;

			if (!regionCache.TryGetValue(enemy, out var cache))
				regionCache[enemy] = cache = new RegionRollupCache();

			return cache.Get(core.Generation, space, () => RegionRollup.Build(space, core.Remembered(owner), anyMemberSees, tick));
		}

		public bool TryGet(uint actorId, out ObservedActor record) => core.TryGet(actorId, out record);

		int VisibleHarvesters(OpenRA.Player enemy, int slot) =>
			enemy != null && covered.TryGetValue(enemy, out var owner) ? core.Views(owner, slot) : 0;

		// The remembered DetectCloaked carriers of every covered enemy, in player-list order (the same filter as BotFogMemory.KnownDetectors).
		IEnumerable<BotKnownDetector> KnownDetectors(World world, int maxAgeTicks)
		{
			var players = world.Players;
			var tick = world.WorldTick;
			for (var owner = 0; owner < players.Length; owner++)
			{
				var enemy = players[owner];
				if (!covered.ContainsKey(enemy))
					continue;

				foreach (var seen in core.Remembered(owner))
					if (seen.Detector && seen.DetectorRangeCells > 0 && tick - seen.LastSeenTick <= maxAgeTicks)
						yield return new BotKnownDetector(seen.Location, seen.DetectorRangeCells, seen.LastSeenTick, enemy);
			}
		}

		bool AnyMemberSees(CPos cell)
		{
			foreach (var m in living)
				if (m.Player.Shroud.IsVisible(cell))
					return true;

			return false;
		}

		// F1 (Fable review of d9031be7): a pass walks the frozen layer of ONE member, the one whose Rebuild asked. The members' Rebuilds are staggered, so a team walks each layer once per interval
		// (the old per-bot cost) and the table keeps what the other members' layers gave on their own turns. A second member asking in a tick that was already served is topped up with its own layer.
		bool Serve(World world, Member asker)
		{
			var tick = world.WorldTick;
			if (core.Tick == tick)
			{
				TopUp(world, tick, asker);
				return true;
			}

			if (declinedTick == tick)
				return false;

			PrimeObservation();
			Run(world, tick, asker);
			return core.Tick == tick;
		}

		// N1: the step 4 scan runs lazily inside the first Armed read of a tick. Take it here, before the pass opens its stopwatch and SIM-AGG span, so the pass time is the pass.
		void PrimeObservation()
		{
			foreach (var m in members)
			{
				if (m.Player.WinState != WinState.Undefined)
					continue;

				m.Observation ??= m.Player.PlayerActor.TraitsImplementing<IBotTeamObservation>().FirstOrDefault();
				_ = m.Observation?.Armed;
			}
		}

		// The frozen entries of ONE member's layer that belong to a covered enemy, gathered into scratch (nothing is stored). False = over the pass budget.
		bool GatherFrozen(Member m, Dictionary<OpenRA.Player, int> coveredOwners, ref long work)
		{
			var layer = m.Player.FrozenActorLayer;
			if (layer == null)
				return true;

#if CAMEO_DEV_LOGGING
			frozenWalks++;
#endif
			var skipFrozen = m.Fog.SkipFrozen;
			foreach (var fa in layer.FrozenActorsInRegion(m.Player.World.Map.AllCells))
			{
				work++;
				if (!WithinBudget(work))
					return false;

				if (!fa.IsValid || fa.Owner == null || !coveredOwners.TryGetValue(fa.Owner, out var frozenOwner))
					continue;

				if (BotFogMemory.FrozenUnrememberable(fa.Hidden, fa.Shrouded, skipFrozen))
					continue;

				frozenScratch.Add((frozenOwner, fa));
			}

			return true;
		}

		// The gathered frozen entries, stored for ids the table does not hold yet (a frozen entry never replaces a known id: the old walk's rule).
		int StoreFrozen(int tick)
		{
			var stored = 0;
			foreach (var (frozenOwner, fa) in frozenScratch)
			{
				if (core.Contains(frozenOwner, fa.ID))
					continue;

				core.Put(frozenOwner, fa.ID, writerFog.RecordFrozen(fa, fa.Owner, tick), false);
#if CAMEO_DEV_LOGGING
				proofFrozen++;
#endif
				stored++;
			}

			frozenScratch.Clear();
			return stored;
		}

		// A second asker in an already served tick: its own layer, for ids the table lacks. A record whose cell some living member sees now is skipped (the pass's forget rule would drop it at once).
		// Over the budget the top-up is skipped, not declined: the published table stays valid, it just lacks this member's layer until its next turn.
		void TopUp(World world, int tick, Member asker)
		{
			if (asker.FrozenWalkedTick == tick || asker.Player.WinState != WinState.Undefined || !living.Contains(asker))
				return;

#if CAMEO_DEV_LOGGING
			var topStart = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
			asker.FrozenWalkedTick = tick;
			frozenScratch.Clear();
			long work = 0;
			if (!GatherFrozen(asker, covered, ref work))
			{
#if CAMEO_DEV_LOGGING
				proofTopDeclined++;
				NoteTopCost(topStart, work);
#endif
				frozenScratch.Clear();
				return;
			}

			frozenScratch.RemoveAll(e => AnyMemberSees(world.Map.CellContaining(e.Frozen.CenterPosition)));
			if (StoreFrozen(tick) > 0)
				core.Touch();
#if CAMEO_DEV_LOGGING
			topUps++;
			NoteTopCost(topStart, work);
#endif
		}

#if CAMEO_DEV_LOGGING
		void NoteTopCost(long start, long work)
		{
			proofTopWorkMax = Math.Max(proofTopWorkMax, work);
			proofTopUsMax = Math.Max(proofTopUsMax, (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000000 / System.Diagnostics.Stopwatch.Frequency);
		}
#endif

		void Decline(int tick, long span, string why)
		{
			// Declined whole: nothing was stored this tick, the old table stays as it was and every member Rebuild keeps its own per-bot path.
			declinedTick = tick;
			DeclinedWhy = why;
			SimAgg.End(span, SimPass.BotModule, typeof(TeamMemoryBoard));
#if CAMEO_DEV_LOGGING
			declinedPasses++;
			if (tick - lastDeclineLogTick >= 250)
			{
				lastDeclineLogTick = tick;
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(members.Count == 0 ? null : members[0].Player.World))
					Log.Write("debug", $"TEAM-MEMORY declined tick={tick} why={why} members={members.Count} budget={PassBudget} declined_total={declinedPasses}");
			}
#endif
		}

		void Run(World world, int tick, Member asker)
		{
			var span = SimAgg.Begin();
#if CAMEO_DEV_LOGGING
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			passes++;
#endif
			living.Clear();
			alive.Clear();
			foreach (var m in members)
			{
				var isAlive = m.Player.WinState == WinState.Undefined;
				alive.Add(isAlive);
				if (isAlive)
					living.Add(m);
			}

			var writerAt = TeamMemoryCore<ObservedActor>.WriterOf(alive);
			if (writerAt < 0)
			{
				// Every member is defeated: the board is dropped (design E6).
				core.Clear();
				covered.Clear();
				Decline(tick, span, "team gone");
				return;
			}

			var writer = members[writerAt];
			writerFog = writer.Fog;

			// F3: the team key is "lowest name among me and my allies", which is not a mutual group. A shared sighting is a visibility claim, so the pass runs only when every living member is allied with every other.
			foreach (var a in living)
				foreach (var b in living)
					if (a != b && !a.Player.IsAlliedWith(b.Player))
					{
						Decline(tick, span, "not mutually allied");
						return;
					}

			// Every living member's sight must be in the step 4 list, or the table would miss what that member sees (and a member the list does not know cannot be asked for its overlay).
			foreach (var m in living)
			{
				m.Observation ??= m.Player.PlayerActor.TraitsImplementing<IBotTeamObservation>().FirstOrDefault();
				if (m.Observation == null || !m.Observation.Armed)
				{
					Decline(tick, span, "visible set not serving");
					return;
				}
			}

			// The enemies the board records: eligible players every living member is at war with. Others keep the per-bot memory of the bots that see them as enemies.
			nextCovered.Clear();
			nextCoveredList.Clear();
			var players = world.Players;
			for (var i = 0; i < players.Length; i++)
			{
				var p = players[i];
				if (!MasterAiBotModule.IsEligible(p))
					continue;

				var enemyOfAll = true;
				foreach (var m in living)
					if (m.Player == p || m.Player.RelationshipWith(p) != PlayerRelationship.Enemy)
					{
						enemyOfAll = false;
						break;
					}

				if (enemyOfAll)
				{
					nextCovered[p] = i;
					nextCoveredList.Add(p);
				}
			}

			// The work is known before anything is stored: the step 4 list, then the frozen entries of each living member in member order (gathered into scratch, so a pass over budget stores nothing).
			var visible = writer.Observation.VisibleEnemies;
			long work = visible.Count;
			if (!WithinBudget(work))
			{
				Decline(tick, span, "budget");
				return;
			}

			frozenScratch.Clear();
			asker.FrozenWalkedTick = tick;
			if (living.Contains(asker) && !GatherFrozen(asker, nextCovered, ref work))
			{
				frozenScratch.Clear();
				Decline(tick, span, "budget");
				return;
			}

			// Publication: from here the pass cannot be declined. Live records first (actor-id order, as the step 4 list is), then the frozen ones for ids the table does not hold yet.
			core.Begin();
#if CAMEO_DEV_LOGGING
			// Rotate the sampled list index without a new actor scan or a random draw.
			var sample = visible.Count == 0 ? -1 : (int)((uint)passes % (uint)visible.Count);
#endif
			foreach (var a in visible)
			{
#if CAMEO_DEV_LOGGING
				var checkSight = sample-- == 0;
#endif
				if (!TeamVisibleSetRules.ServesEntry(a.IsInWorld, a.IsDead) || !nextCovered.TryGetValue(a.Owner, out var owner) || !a.Info.HasTraitInfo<IOccupySpaceInfo>())
					continue;

				var record = writer.Fog.RecordLive(a, a.Owner, tick);
				record.FirstSeenTick = core.FirstSeenOf(owner, a.ActorID, tick);
				core.Put(owner, a.ActorID, record, true);
#if CAMEO_DEV_LOGGING
				proofLive++;
				if (checkSight && writer.Observation is BotTeamObservation snapshot)
				{
					proofChecked++;
					var seen = false;
					foreach (var member in living)
						if (snapshot.PublishedSight(a.ActorID, member.Player))
						{
							seen = true;
							break;
						}

					if (!seen)
					{
						proofNoSight++;
						proofLastMiss = a.ActorID;
					}
				}
#endif

				// What the old Observe returned for one bot: the harvesters that bot itself views, here per member by the step 4 overlay.
				if (record.Harvester)
					foreach (var m in living)
						if (m.Observation.IsVisibleTo(a, m.Player))
							core.AddView(owner, m.Slot);
			}

			StoreFrozen(tick);
			core.End(tick, anyMemberSees, writer.Fog.ObservationTimeoutTicks);
			(covered, nextCovered) = (nextCovered, covered);
			(coveredList, nextCoveredList) = (nextCoveredList, coveredList);
			SimAgg.End(span, SimPass.BotModule, typeof(TeamMemoryBoard));
#if CAMEO_DEV_LOGGING
			proofWorkMax = Math.Max(proofWorkMax, work);
			proofUsMax = Math.Max(proofUsMax, (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000000 / System.Diagnostics.Stopwatch.Frequency);
			if (tick - lastTotalsLogTick >= 600)
			{
				lastTotalsLogTick = tick;
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"TEAM-MEMORY totals tick={tick} passes={passes} frozen_walks={frozenWalks} top_ups={topUps} declined={declinedPasses} living={living.Count} region_rollups_built={RegionRollupsBuilt()} region_rollups_shared={RegionRollupsShared()}"
						+ $" writer={writer.Player.InternalName} budget={PassBudget} work_max={proofWorkMax} pass_us_max={proofUsMax} top_work_max={proofTopWorkMax} top_us_max={proofTopUsMax} top_declined={proofTopDeclined}"
						+ $" live_writes={proofLive} frozen_writes={proofFrozen} sight_checked={proofChecked} no_sight={proofNoSight} last_miss={proofLastMiss}");
			}

			var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			if (ms >= 1.0)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"TEAM-MEMORY pass tick={tick} members={members.Count} living={living.Count} listed={visible.Count} frozen_work={work - visible.Count} ms={ms:F2} passes={passes} frozen_walks={frozenWalks} top_ups={topUps}");
#endif
		}

#if CAMEO_DEV_LOGGING
		// DEV verify: the old per-bot walk ran for this enemy next to the team pass. The team table must CONTAIN the bot's old record ids; a missing one is explained when a living member sees
		// its cell now (the team forget rule), an extra one when it was written this pass from a living member's view or frozen layer (an older extra is carried from an earlier pass).
		// Counting only: nothing here feeds a decision, and no order matters (the lines carry the ids).
		void CompareWith(World world, OpenRA.Player enemy, Dictionary<uint, ObservedActor> own)
		{
			if (!OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				return;

			if (!covered.TryGetValue(enemy, out var owner))
				return;

			var tick = world.WorldTick;
			verifyCompared++;
			foreach (var pair in own)
			{
				if (core.Contains(owner, pair.Key))
					continue;

				if (AnyMemberSees(pair.Value.Location))
				{
					verifyMissingExplained++;
					continue;
				}

				verifyMissing++;
				VerifyLine($"TEAM-MEMORY MISMATCH missing in team table enemy={enemy.InternalName} id={pair.Key} cell={pair.Value.Location} last_seen={pair.Value.LastSeenTick} tick={tick}");
			}

			foreach (var record in core.Remembered(owner))
			{
				if (own.ContainsKey(record.ActorID))
					continue;

				if (record.LastSeenTick < tick)
				{
					verifyExtraCarried++;
					continue;
				}

				var actor = world.GetActorById(record.ActorID);
				var explained = false;
				foreach (var m in living)
				{
					if (actor != null && m.Observation != null && m.Observation.IsVisibleTo(actor, m.Player))
					{
						verifyExtraLive++;
						explained = true;
						break;
					}

					var frozen = m.Player.FrozenActorLayer?.FromID(record.ActorID);
					if (frozen != null && frozen.IsValid)
					{
						verifyExtraFrozen++;
						explained = true;
						break;
					}
				}

				if (!explained)
				{
					verifyExtraUnexplained++;
					VerifyLine($"TEAM-MEMORY MISMATCH extra record neither viewed nor frozen enemy={enemy.InternalName} id={record.ActorID} cell={record.Location} tick={tick}");
				}
			}

			if (tick - lastVerifyLogTick >= 250)
			{
				lastVerifyLogTick = tick;
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"TEAM-MEMORY verify tick={tick} generation={core.Generation} compared={verifyCompared} missing_explained_by_ally_view={verifyMissingExplained} missing={verifyMissing} extra_live={verifyExtraLive} extra_frozen={verifyExtraFrozen} extra_carried={verifyExtraCarried} extra_unexplained={verifyExtraUnexplained} lines_suppressed={Math.Max(0, verifyLines - 20)}");
				verifyCompared = verifyMissingExplained = verifyMissing = verifyExtraLive = verifyExtraFrozen = verifyExtraCarried = verifyExtraUnexplained = verifyLines = 0;
			}
		}

		// One line per mismatch, at most 20 per summary window (the rest are counted in the summary), so a systematic difference cannot flood the log.
		void VerifyLine(string text)
		{
			if (verifyLines++ < 20)
				Log.Write("bot-situation", text);
		}
#endif
	}
}
