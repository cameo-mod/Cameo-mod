#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using OpenRA.FileSystem;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	[TraitLocation(SystemActors.Player)]
	[Desc("EL-0 (AI_ARCHITECTURE 12.30, DESIGN 19.13): RECORD-ONLY engagement log. Clusters this bot's combat events (own actors hit by an",
		"enemy via IBotRespondToAttack, enemies it damages via INotifyAppliedDamage) into engagements and writes one scored line per closed",
		"fight plus an army posture line every PostureIntervalTicks to cameo-ai-engagements.jsonl. It issues no orders, grants no",
		"conditions and keeps no state another module reads; its writer only appends at game over on the host, outside replays.")]
	public class EngagementLogBotModuleInfo : ConditionalTraitInfo
	{
		[Desc("BM_live_combat_model: the logged prediction reads the balance pipeline's",
			"effective-damage model instead of the classic main-warhead DPS. False = classic,",
			"bit-identical.")]
		public readonly bool UseEffectiveDamageModel = false;

		[Desc("BWM step 5 slice 6 (row fog_engagement_attacker, capability): a hit on an own actor names its attacker (id, type, cell) only while the bot can see the attacker at that moment.",
			"An unseen attacker is recorded as unknown (id 0, no type, no cell); the hit and its damage still count, so the engagement totals InMatchAdapt reads are unchanged.",
			"False = the attacker is named whether or not it is visible (the old rule).")]
		public readonly bool FogEngagementAttacker = false;

		public override object Create(ActorInitializer init) { return new EngagementLogBotModule(init.Self, this); }
	}

	public class EngagementLogBotModule : ConditionalTrait<EngagementLogBotModuleInfo>, IBotTick, IBotRespondToAttack, INotifyAppliedDamage, IBotEventReceiver, IBotAttackSnapshotter
	{
		/// <summary>The per-type facts the log needs, read once per actor type from the rules.</summary>
		sealed class UnitFlags
		{
			public int Value;
			public bool Building, Armed, Defence, Harvester, Mobile, Combat, BaseBuilding, Deployable, Host;
			public int RangeCells;
			public string Name;
			public BotUnitProfile Profile;
		}

		sealed class OwnUnit
		{
			public Actor Actor;
			public uint Id;
			public int X, Y;
			public UnitFlags F;
			public bool Artillery;
		}

		readonly struct ScanHit
		{
			public readonly uint Id;
			public readonly int X, Y;
			public readonly UnitFlags F;

			public ScanHit(uint id, int x, int y, UnitFlags f) { Id = id; X = x; Y = y; F = f; }
		}

		readonly OpenRA.Player player;
		readonly World world;
		readonly EngagementTracker tracker = new(EngagementConstants.RadiusCells, EngagementConstants.QuietTicks);
		readonly Dictionary<ActorInfo, UnitFlags> flagsCache = new();
		readonly List<OwnUnit> ownUnits = new();
		readonly Dictionary<uint, PositionRing> rings = new();
		readonly HashSet<uint> ringsSeen = new();
		readonly List<(int X, int Y)> ownBases = new();
		readonly Dictionary<uint, (int X, int Y)> enemyBases = new();
		readonly Dictionary<uint, (int X, int Y, int Tick)> buildingsUnderAttack = new();
		readonly Dictionary<int, List<(Actor Actor, int Value)>> truthActors = new();

		// PRIORS-CARRY (SPEC_2026-10-04): the resolved warhead tag table + rules fingerprint, once per ruleset.
		// Record-only like the rest of the module — nothing reads it back into a decision.
		sealed class BalanceStats
		{
			public string Fingerprint = "";
			public Dictionary<string, List<(string Tag, string Type)>> Warheads;
			public readonly Dictionary<ActorInfo, List<(string Tag, IReadOnlyDictionary<string, int> Versus)>> Deliveries = new();
		}

		static readonly ConditionalWeakTable<Ruleset, BalanceStats> BalanceStatsCache = new();

		AiEngagementLogWriter sink;
		IBotUnitRoles roles;
		bool resolved;
		bool loggable;
		AblationLatch ablateFogAttacker; // ABLATE-01 hook fog_engagement_attacker
		int nextSampleTick;
		int nextBaseRefreshTick;
		int nextEnemyBaseRefreshTick;
		int nextPostureTick = EngagementConstants.PostureIntervalTicks;
		int postureCount;
		bool phaseSeeded;

		// MATCH_LOG_ROWS_01 (DEV log only): true while the development log sink is on. Every field and row of that patch is filled or
		// written only behind this flag, so an official build does none of this work.
		bool detail;
		int nextCoverTick = EngagementDetail.CoverIntervalTicks;
		int coverCount;
		int[] coverHits, coverLastHitTick;

		/// <summary>Running sum of total_milli over this match's closed non-skirmish engagements (seen-side only).
		/// Read by the gated InMatchAdaptBotModule; the log itself stays record-only.</summary>
		public int RunningTotalMilli { get; private set; }

		public int ClosedEngagementCount { get; private set; }

#if CAMEO_DEV_LOGGING
		public CameoLogHub JoinHub { private get; set; }
#endif
		public EngagementLogBotModule(Actor self, EngagementLogBotModuleInfo info)
			: base(info)
		{
			player = self.Owner;
			world = self.World;
			_ = ablateFogAttacker.Off(player, AblationIds.FogEngagementAttacker); // LATCH-LOAD-01: resolved at creation, never first from an event
		}

		bool FogAttackerOn => Info.FogEngagementAttacker && !ablateFogAttacker.Off(player, AblationIds.FogEngagementAttacker);

		// Called by the DEV-only engagement writer before simulation ticks begin. Keeping the
		// cache fill behind the installed sink prevents the first engagement close from doing
		// manifest parsing and hashing inside BotTick; release builds retain the inert sink path.
		#if CAMEO_DEV_LOGGING
		public void PrewarmBalanceMetadataForDevelopmentLog()
		{
			if (world.WorldActor.TraitOrDefault<CameoLogHub>()?.Sink.Enabled == true)
				_ = Balance();
		}
		#endif

		bool Ready()
		{
			if (IsTraitDisabled)
				return false;

			if (!resolved)
			{
				resolved = true;
				loggable = player.IsBot && !player.NonCombatant && !player.PlayerReference.NonCombatant;
				sink = loggable ? world.WorldActor.TraitOrDefault<AiEngagementLogWriter>() : null;
				if (sink != null && sink.Active)
					sink.RegisterFlush(CloseAllAtMatchEnd);
			}

			return sink != null && sink.Active && player.WinState == WinState.Undefined;
		}

		// ── hooks ──────────────────────────────────────────────────────────────────────────────────────────────────

		// STAGGER_DESIGN_06 7.1 (Opus condition): RunningTotalMilli feeds InMatchAdaptBotModule, so this log is NOT decision-free.
		// A gated bot's hits are therefore captured at event time (a snapshot event) and applied at its slot; every other path
		// applies the same snapshot at once, which is today's synchronous behaviour. Apply reads only the snapshot and the rules.
		readonly EngagementHitEvent scratch = new();

		// ENGLOG-NRE-FIX: Actor.Location and Actor.CenterPosition both dereference Actor.OccupiesSpace, which is null for an actor
		// without an IOccupySpace trait (PB01-C29-s1-DZFon crashed in Capture on an in-world attacker like that, tick ~28384). Such an
		// actor has no position at all, so there is nothing to fall back to: a subject without one is not logged (the Wanted checks),
		// and an attacker without one is logged with AttackerHasPos false (AttackerX/Y are then not an attack point; NoteEnemyDefence
		// skips it). Every actor that has a position is logged exactly as before.
		internal static bool TryCell(IOccupySpace occupies, out CPos cell)
		{
			cell = occupies != null ? occupies.TopLeft : CPos.Zero;
			return occupies != null;
		}

		bool HurtWanted(Actor self, AttackInfo e)
		{
			if (!Ready() || e.Attacker == null || e.Attacker.Disposed || e.Damage == null || e.Damage.Value <= 0 || !self.IsInWorld
				|| self.OccupiesSpace == null)
				return false;

			return e.Attacker.Owner != null && !e.Attacker.Owner.NonCombatant && player.RelationshipWith(e.Attacker.Owner) == PlayerRelationship.Enemy;
		}

		bool DealtWanted(Actor damaged, AttackInfo e)
		{
			if (!Ready() || damaged == null || damaged.Disposed || !damaged.IsInWorld || e.Damage == null || e.Damage.Value <= 0
				|| damaged.OccupiesSpace == null)
				return false;

			return damaged.Owner != null && !damaged.Owner.NonCombatant && player.RelationshipWith(damaged.Owner) == PlayerRelationship.Enemy;
		}

		void IBotRespondToAttack.RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			// A gated bot never reaches here from a queued attack: ModularBot skips snapshotters there and posts SnapshotAttack.
			if (HurtWanted(self, e))
				Apply(Capture(scratch, true, world.WorldTick, self, e));
		}

		BotEvent IBotAttackSnapshotter.SnapshotAttack(Actor self, AttackInfo e) =>
			HurtWanted(self, e) ? Capture(new EngagementHitEvent(), true, world.WorldTick, self, e) : null;

		void IBotEventReceiver.ReceiveBotEvent(BotEvent ev)
		{
			if (ev is EngagementHitEvent hit)
				Apply(hit);
		}

		void INotifyAppliedDamage.AppliedDamage(Actor self, Actor damaged, AttackInfo e)
		{
			if (!DealtWanted(damaged, e))
				return;

			var tick = world.WorldTick;
			var bot = ModularBot.ActiveOf(player);
			if (bot != null && bot.TryDefer(() =>
			{
				var snapshot = Capture(new EngagementHitEvent(), false, tick, damaged, e);
				snapshot.Recipient = bot.KeyOf(this);
				return snapshot;
			}))
				return;

			Apply(Capture(scratch, false, tick, damaged, e));
		}

		// Everything Apply reads, taken at event time. The health is read only for a building (TrackBuilding is its one reader).
		EngagementHitEvent Capture(EngagementHitEvent ev, bool hurt, int tick, Actor subject, AttackInfo e)
		{
			var loc = subject.Location;
			ev.Hurt = hurt;
			ev.EventTick = tick;
			ev.SubjectId = subject.ActorID;
			ev.SubjectType = subject.Info.Name;
			ev.X = loc.X;
			ev.Y = loc.Y;
			ev.Dead = e.DamageState == DamageState.Dead;
			ev.Damage = e.Damage.Value;

			ev.Hp = 0;
			ev.MaxHp = 1;
			if (FlagsOf(subject.Info).Building || (detail && !hurt)) // MATCH_LOG_ROWS_01: the health of every target the bot hits, for overkill
			{
				var health = subject.TraitOrDefault<IHealth>();
				ev.MaxHp = Math.Max(1, health?.MaxHP ?? 1);
				ev.Hp = health?.HP ?? 0;
			}

			var attacker = e.Attacker;

			// fog_engagement_attacker: a human who is hit knows "I was hit"; he names the attacker only if he sees it. The test runs here, at event time
			// (Capture is reached from SnapshotAttack / RespondToAttack inside Damaged, never from a deferred slot), and an unseen attacker is recorded as unknown.
			// Only the hurt side: on the dealt side the attacker is an own actor. The damage is untouched, so RunningTotalMilli (InMatchAdapt) still counts the hit.
			if (hurt && FogAttackerOn && !DefenceCentreCA.AttackerSeen(attacker, player))
				attacker = null;

			ev.AttackerId = attacker?.ActorID ?? 0;
			ev.AttackerType = attacker?.Info.Name ?? "";
			ev.AttackerAlive = attacker != null && !attacker.Disposed;
			ev.AttackerInWorld = ev.AttackerAlive && attacker.IsInWorld;

			// ENGLOG-NRE-FIX (Opus): X, Y are an attack point only when AttackerHasPos; (0, 0) otherwise and never read as one.
			var al = CPos.Zero;
			ev.AttackerHasPos = ev.AttackerInWorld && TryCell(attacker.OccupiesSpace, out al);
			ev.AttackerX = al.X;
			ev.AttackerY = al.Y;

			return ev;
		}

		void Apply(EngagementHitEvent h)
		{
			var f = FlagsOf(world.Map.Rules.Actors[h.SubjectType]);
			var state = Locate(h.EventTick, h.X, h.Y);

			if (h.Hurt)
			{
				state.OwnHurtEvents++;
				if (state.FirstOwnHurtTick < 0)
					state.FirstOwnHurtTick = h.EventTick;

				NoteEnemyDefence(state, h.AttackerId, h.AttackerType, h.AttackerInWorld && h.AttackerHasPos, h.AttackerX, h.AttackerY);

				if (detail)
				{
					if (state.VictimRole.Length == 0)
						state.VictimRole = EngagementDetail.VictimRole(f.Harvester, f.Defence, f.Building, f.Building || f.Harvester ? null : Roles()?.PrimaryRoleOf(f.Name));
					if (f.Harvester)
						state.OwnHarvesterHurtEvents++;
					if (h.AttackerInWorld && h.AttackerHasPos)
						NoteCoverHit(h);
				}

				if (f.Building)
				{
					buildingsUnderAttack[h.SubjectId] = (h.X, h.Y, h.EventTick);
					TrackBuilding(state, h.SubjectId, true, f, h);
					if (h.Dead)
						state.OwnBuildingsLost++;
					return;
				}

				if (!h.Dead)
					return;

				state.OwnLostUnits++;
				state.OwnLostUnitValue += f.Value;
				var role = Roles()?.PrimaryRoleOf(f.Name) ?? "unclassified";
				state.LostByRole[role] = state.LostByRole.GetValueOrDefault(role) + f.Value;
				foreach (var d in state.Defences)
					if (EngagementGeometry.Dist2(h.X, h.Y, d.X, d.Y) <= (long)d.RangeCells * d.RangeCells)
					{
						state.IntoDefencesValue += f.Value;
						break;
					}

				return;
			}

			state.OwnDealtEvents++;
			if (detail)
			{
				// MATCH_LOG_ROWS_01: the health a target had after the bot's last hit on it. A first hit that kills assumes full health; damage
				// or healing by others between two hits is not seen. The overkill sum is an estimate, not a bound.
				state.TargetHp ??= new Dictionary<uint, int>();
				state.DealtDamage += h.Damage;
				if (h.Dead)
					state.OverkillDamage += EngagementDetail.Overkill(h.Damage, state.TargetHp.TryGetValue(h.SubjectId, out var left) ? left : h.MaxHp);
				state.TargetHp[h.SubjectId] = h.Dead ? 0 : h.Hp;
			}

			if (state.FirstOwnMobileDealtTick < 0 && h.AttackerAlive)
			{
				var af = FlagsOf(world.Map.Rules.Actors[h.AttackerType]);
				if (af.Mobile && af.Combat)
					state.FirstOwnMobileDealtTick = h.EventTick;
			}

			if (f.Defence)
				NoteEnemyDefence(state, h.SubjectId, h.SubjectType, true, h.X, h.Y);

			if (f.Building)
			{
				TrackBuilding(state, h.SubjectId, false, f, h);
				if (f.BaseBuilding)
					enemyBases[h.SubjectId] = (h.X, h.Y);
			}

			if (!h.Dead)
				return;

			if (f.Defence)
			{
				state.EnemyKilledDefences++;
				state.EnemyKilledDefenceValue += f.Value;
			}
			else if (f.Building)
			{
				state.EnemyBuildingsKilled++;
				state.EnemyKilledBuildingValue += f.Value;
			}
			else if (f.Harvester)
			{
				state.EnemyHarvestersKilled++;
				state.EnemyKilledHarvesterValue += f.Value;
			}
			else
			{
				state.EnemyKilledUnits++;
				state.EnemyKilledUnitValue += f.Value;
			}
		}

		void IBotTick.BotTick(IBot bot)
		{
			if (!Ready())
				return;

			// QW-B: with phase-offset timers the three cadences start on the bot's phase of their interval; the reloads are unchanged.
			if (!phaseSeeded)
			{
				phaseSeeded = true;
				detail = world.WorldActor.TraitOrDefault<OpenRA.Mods.CA.Traits.CameoLogHub>()?.Sink.Enabled == true;
				if (detail && BotSlotPhases.TryResolve(bot, EngagementDetail.CoverIntervalTicks, out var coverPhase))
					nextCoverTick = EngagementDetail.CoverIntervalTicks + coverPhase; // each bot writes its cover line on its own phase
				if (BotSlotPhases.TryResolve(bot, EngagementConstants.SampleIntervalTicks, out var samplePhase))
					nextSampleTick = samplePhase <= world.WorldTick ? 0 : samplePhase; // 0 = unarmed: first visit fires, reload v + K
				if (BotSlotPhases.TryResolve(bot, EngagementConstants.PostureIntervalTicks, out var posturePhase))
				{
					nextPostureTick = EngagementConstants.PostureIntervalTicks + posturePhase;
					nextBaseRefreshTick = posturePhase;
				}
			}

			var tick = world.WorldTick;
			if (BotPeriod.CarryDue(ref nextSampleTick, tick, EngagementConstants.SampleIntervalTicks))
			{
				SampleOwnUnits(tick);
				UpdateDirectEntry();
				if (detail && tracker.Open.Count > 0)
				{
					SampleMotion(tick);
					SampleGarrisons();
				}
			}

			if (tracker.Open.Count > 0)
				CloseDue(tick);

			if (tick >= nextPostureTick)
			{
				nextPostureTick = tick + EngagementConstants.PostureIntervalTicks;
				WritePosture(tick);
			}

			if (detail && tick >= nextCoverTick)
			{
				nextCoverTick = tick + EngagementDetail.CoverIntervalTicks;
				WriteCover(tick);
			}
		}

		// ── segmentation ───────────────────────────────────────────────────────────────────────────────────────────

		EngagementState Locate(int tick, int x, int y)
		{
			var state = tracker.Locate(tick, x, y, out var created);
			if (created)
				Begin(state, tick, x, y);
			return state;
		}

		void Begin(EngagementState s, int tick, int x, int y)
		{
			// Approach vector: where the own units now in the fight stood ~150 ticks ago, from the ring buffers (no world query).
			foreach (var u in ownUnits)
			{
				if (!u.F.Mobile || !u.F.Combat || EngagementGeometry.Dist2(u.X, u.Y, x, y) > EngagementConstants.RadiusCells * EngagementConstants.RadiusCells)
					continue;

				if (rings.TryGetValue(u.Id, out var ring) && ring.TryOlder(tick, EngagementConstants.ApproachWindowTicks, out var ox, out var oy))
				{
					s.ApproachDx += u.X - ox;
					s.ApproachDy += u.Y - oy;
					s.ApproachUnits++;
				}
			}

			s.ArmyDistAtStartCells = ArmyCentroid(out var ax, out var ay, out _, out _) ? EngagementGeometry.DistCells(ax, ay, x, y) : -1;
			s.SeenStart = BuildSeen(tick, x, y, s);
			s.SeenStart.ArmyDistCells = s.ArmyDistAtStartCells;
			if (detail)
				CountDeployed(s, x, y);
			BeginTruth(s, tick, x, y);
		}

		void CloseDue(int tick)
		{
			foreach (var s in tracker.CollectQuiet(tick))
				Close(s, tick, "quiet");

			if (tracker.Open.Count == 0)
				return;

			List<EngagementState> gone = null;
			foreach (var s in tracker.Open)
			{
				if (tick - s.LastEventTick < EngagementConstants.SideGoneQuietTicks || tick < s.NextSideCheckTick)
					continue;

				s.NextSideCheckTick = tick + EngagementConstants.SideGoneQuietTicks;
				if (SideGone(s, tick))
				{
					gone ??= new List<EngagementState>();
					gone.Add(s);
				}
			}

			if (gone == null)
				return;

			foreach (var s in gone)
			{
				tracker.Close(s);
				Close(s, tick, "side_gone");
			}
		}

		void CloseAllAtMatchEnd(int tick)
		{
			foreach (var s in tracker.CloseAll())
				Close(s, tick, "match_end");
		}

		bool SideGone(EngagementState s, int tick)
		{
			var r2 = EngagementConstants.RadiusCells * EngagementConstants.RadiusCells;
			var cx = s.CentroidX;
			var cy = s.CentroidY;
			var ownLeft = false;
			foreach (var u in ownUnits)
				if (EngagementGeometry.Dist2(u.X, u.Y, cx, cy) <= r2) { ownLeft = true; break; }

			if (!ownLeft)
				return true;

			foreach (var h in SeenScan(cx, cy, EngagementConstants.RadiusCells))
				if (h.F.Armed)
					return false;

			return true;
		}

		// ── own state ──────────────────────────────────────────────────────────────────────────────────────────────

		// One pass over own armed actors every SampleIntervalTicks (not per tick): the unit/defence snapshot, the ring buffers.
		void SampleOwnUnits(int tick)
		{
			ownUnits.Clear();
			ringsSeen.Clear();
			foreach (var a in world.ActorsHavingTrait<AttackBase>(t => !t.IsTraitDisabled))
			{
				if (a.Owner != player || !a.IsInWorld || a.IsDead || a.OccupiesSpace == null) // ENGLOG-NRE-FIX: no position
					continue;

				var f = FlagsOf(a.Info);
				var loc = a.Location;
				ownUnits.Add(new OwnUnit
				{
					Actor = a,
					Id = a.ActorID,
					X = loc.X,
					Y = loc.Y,
					F = f,
					Artillery = f.Mobile && f.Combat && Roles()?.PrimaryRoleOf(f.Name) == BotUnitRole.Artillery,
				});

				if (!f.Mobile || !f.Combat)
					continue;

				if (!rings.TryGetValue(a.ActorID, out var ring))
					rings[a.ActorID] = ring = new PositionRing();
				ring.Add(tick, loc.X, loc.Y);
				ringsSeen.Add(a.ActorID);
			}

			if (rings.Count != ringsSeen.Count)
				foreach (var id in rings.Keys.Where(id => !ringsSeen.Contains(id)).ToList())
					rings.Remove(id);

			if (tick >= nextBaseRefreshTick)
			{
				nextBaseRefreshTick = tick + EngagementConstants.PostureIntervalTicks;
				ownBases.Clear();
				foreach (var b in world.ActorsHavingTrait<BaseBuilding>())
					if (b.Owner == player && b.IsInWorld && !b.IsDead)
						ownBases.Add((b.Location.X, b.Location.Y));
			}

			if (tick >= nextEnemyBaseRefreshTick)
			{
				nextEnemyBaseRefreshTick = tick + EngagementConstants.EnemyBaseRefreshTicks;
				RefreshEnemyBases();
			}

			foreach (var id in buildingsUnderAttack.Where(kv => tick - kv.Value.Tick > EngagementConstants.UnderAttackWindowTicks).Select(kv => kv.Key).ToList())
				buildingsUnderAttack.Remove(id);
		}

		// Enemy construction yards as SEEN: the player's own frozen-actor layer (visible or remembered), never the live world.
		void RefreshEnemyBases()
		{
			var layer = player.FrozenActorLayer;
			if (layer == null)
				return;

			foreach (var fa in layer.FrozenActorsInRegion(world.Map.AllCells, false))
			{
				if (!fa.IsValid || fa.Owner == null || player.RelationshipWith(fa.Owner) != PlayerRelationship.Enemy)
					continue;

				if (FlagsOf(fa.Info).BaseBuilding)
				{
					var cell = world.Map.CellContaining(fa.CenterPosition);
					enemyBases[fa.ID] = (cell.X, cell.Y);
				}
			}
		}

		// A first own non-artillery direct-fire unit inside a seen defence's range: remember the defence value destroyed up to then.
		void UpdateDirectEntry()
		{
			foreach (var s in tracker.Open)
			{
				if (s.DefenceKilledBeforeDirectEntry >= 0 || s.Defences.Count == 0)
					continue;

				foreach (var u in ownUnits)
				{
					if (!u.F.Mobile || !u.F.Combat || u.Artillery)
						continue;

					var inRange = false;
					foreach (var d in s.Defences)
						if (EngagementGeometry.Dist2(u.X, u.Y, d.X, d.Y) <= (long)d.RangeCells * d.RangeCells) { inRange = true; break; }

					if (inRange)
					{
						s.DefenceKilledBeforeDirectEntry = s.EnemyKilledDefenceValue;
						break;
					}
				}
			}
		}

		// ── MATCH_LOG_ROWS_01 (DEV log only; every caller checks `detail`) ───────────────────────────────────────────

		// The own combat units of each open fight, from the snapshot SampleOwnUnits just took (no world query). The motion counts a
		// unit only when it was in the fight at the last sample too.
		void SampleMotion(int tick)
		{
			var r2 = EngagementConstants.RadiusCells * EngagementConstants.RadiusCells;
			foreach (var s in tracker.Open)
			{
				var motion = s.Motion ??= new EngagementMotion();
				motion.Begin(tick);
				var cx = s.CentroidX;
				var cy = s.CentroidY;
				foreach (var u in ownUnits)
				{
					if (!u.F.Mobile || !u.F.Combat || EngagementGeometry.Dist2(u.X, u.Y, cx, cy) > r2)
						continue;

					motion.Add(u.Id, u.X, u.Y);
				}

				motion.End();
			}
		}

		// At the first shot of a fight: how many own units in it can deploy, and how many already are. Read from the same snapshot;
		// the one trait read per deployable unit happens once per fight.
		void CountDeployed(EngagementState s, int x, int y)
		{
			var r2 = EngagementConstants.RadiusCells * EngagementConstants.RadiusCells;
			s.DeployableUnits = 0;
			s.DeployedUnits = 0;
			foreach (var u in ownUnits)
			{
				if (!u.F.Deployable || !u.F.Combat || EngagementGeometry.Dist2(u.X, u.Y, x, y) > r2)
					continue;

				var a = u.Actor;
				if (a == null || a.Disposed || a.IsDead || !a.IsInWorld)
					continue;

				s.DeployableUnits++;
				foreach (var d in a.TraitsImplementing<GrantConditionOnDeploy>())
				{
					if (d.IsTraitDisabled || d.DeployState != DeployState.Deployed)
						continue;

					s.DeployedUnits++;
					break;
				}
			}
		}

		// An own actor near a base was hit by an attacker the log may name: remember which side of that base the attacker stood on.
		void NoteCoverHit(EngagementHitEvent h)
		{
			if (ownBases.Count == 0)
				return;

			// A plain loop over the list: no enumerator is boxed on a path that runs once per hit.
			int bx = 0, by = 0;
			var best = long.MaxValue;
			foreach (var c in ownBases)
			{
				var d2 = EngagementGeometry.Dist2(h.X, h.Y, c.X, c.Y);
				if (d2 >= best)
					continue;

				best = d2;
				bx = c.X;
				by = c.Y;
			}

			if (best > (long)EngagementDetail.CoverRadiusCells * EngagementDetail.CoverRadiusCells)
				return;

			var sector = EngagementDetail.Sector(h.AttackerX - bx, h.AttackerY - by);
			if (sector < 0)
				return;

			coverHits ??= new int[EngagementDetail.Sectors];
			coverLastHitTick ??= new int[EngagementDetail.Sectors];
			coverHits[sector]++;
			coverLastHitTick[sector] = h.EventTick;
		}

		// One defence_cover line every CoverIntervalTicks: the armed own defences on each of the eight sides of the own bases, beside
		// the enemy hits that came from that side so far. Reads only the last unit snapshot and the base list.
		void WriteCover(int tick)
		{
			if (ownBases.Count == 0)
				return;

			var value = new int[EngagementDetail.Sectors];
			var count = new int[EngagementDetail.Sectors];
			foreach (var u in ownUnits)
			{
				if (!u.F.Defence)
					continue;

				var b = NearestOf(ownBases, u.X, u.Y);
				if (EngagementGeometry.DistCells(u.X, u.Y, b.X, b.Y) > EngagementDetail.CoverRadiusCells)
					continue;

				var sector = EngagementDetail.Sector(u.X - b.X, u.Y - b.Y);
				if (sector < 0)
					continue;

				value[sector] += u.F.Value;
				count[sector]++;
			}

			var gameUid = world.LobbyInfo.GlobalSettings.GameUid;
			if (string.IsNullOrEmpty(gameUid))
				gameUid = sink.FallbackGameUid ?? "";

			sink.Append(EngagementRecord.BuildCover(new EngagementHeader
			{
				GameUid = gameUid,
				MapUid = world.Map.Uid,
				Player = AiMatchLogWriter.SeatKey(world, player),
				BotType = player.BotType ?? "",
				Faction = player.Faction.InternalName,
				Personality = PersonalityNow(),
				EndTick = tick,
			}, coverCount++, ownBases.Count, value, count,
				coverHits ?? new int[EngagementDetail.Sectors], coverLastHitTick ?? new int[EngagementDetail.Sectors]));
		}

		// Own actors with fire ports inside an open fight, at the 50-tick sample: how many passengers they hold, how many of those
		// stand at a port, and which of them have a weapon reloading (it shot since the last sample or is shooting now). A weapon
		// that reloads in less than one sample period can be missed at one sample; over a fight of several samples it is seen.
		void SampleGarrisons()
		{
			var r2 = EngagementConstants.RadiusCells * EngagementConstants.RadiusCells;
			foreach (var u in ownUnits)
			{
				if (!u.F.Host)
					continue;

				EngagementState fight = null;
				foreach (var s in tracker.Open)
				{
					if (EngagementGeometry.Dist2(u.X, u.Y, s.CentroidX, s.CentroidY) > r2)
						continue;

					fight = s;
					break;
				}

				var a = u.Actor;
				if (fight == null || a == null || a.Disposed || a.IsDead || !a.IsInWorld)
					continue;

				// TraitsImplementing, never TraitOrDefault: an actor with two traits of one type would throw there, inside the bot tick.
				var stations = a.TraitsImplementing<AttackGarrisoned>().FirstEnabledTraitOrDefault()?.Stations;
				if (stations == null)
					continue;

				var passengers = 0;
				foreach (var cargo in a.TraitsImplementing<Cargo>())
					passengers += cargo.PassengerCount;
				foreach (var garrison in a.TraitsImplementing<OpenRA.Mods.AS.Traits.Garrisonable>())
					passengers += garrison.Garrisoners.Count();

				if (passengers == 0)
					continue;

				fight.Garrisons ??= new Dictionary<uint, EngagementGarrison>();
				if (!fight.Garrisons.TryGetValue(u.Id, out var g))
					fight.Garrisons[u.Id] = g = new EngagementGarrison { Id = u.Id, Name = u.F.Name, X = u.X, Y = u.Y, Ports = stations.Count };

				var stationed = 0;
				for (var i = 0; i < stations.Count; i++)
				{
					var o = stations[i].Occupant;
					if (o == null || o.Disposed || o.IsDead)
						continue;

					stationed++;
					foreach (var arm in o.TraitsImplementing<Armament>())
					{
						if (arm.IsTraitDisabled || arm.FireDelay <= 0)
							continue;

						g.Fired.Add(o.ActorID);
						break;
					}
				}

				g.Passengers = Math.Max(g.Passengers, passengers);
				g.Stationed = Math.Max(g.Stationed, stationed);
			}
		}

		bool ArmyCentroid(out int x, out int y, out int units, out int value)
		{
			long sx = 0, sy = 0;
			units = 0;
			value = 0;
			foreach (var u in ownUnits)
			{
				if (!u.F.Mobile || !u.F.Combat)
					continue;

				sx += u.X;
				sy += u.Y;
				units++;
				value += u.F.Value;
			}

			x = units > 0 ? (int)(sx / units) : 0;
			y = units > 0 ? (int)(sy / units) : 0;
			return units > 0;
		}

		// ── classification ─────────────────────────────────────────────────────────────────────────────────────────

		UnitFlags FlagsOf(ActorInfo info)
		{
			if (flagsCache.TryGetValue(info, out var f))
				return f;

			var profile = BotUnitProfiles.Get(world.Map.Rules, info, Info.UseEffectiveDamageModel);
			var building = info.HasTraitInfo<BuildingInfo>();
			var harvester = info.HasTraitInfo<HarvesterInfo>();
			var hasAttack = info.HasTraitInfo<AttackBaseInfo>();
			flagsCache[info] = f = new UnitFlags
			{
				Name = info.Name,
				Profile = profile,
				Value = info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0,
				Building = building,
				Harvester = harvester,
				Armed = hasAttack && profile.Weapons.Length > 0,
				Defence = building && hasAttack && profile.Weapons.Length > 0,
				Combat = hasAttack && !building && !harvester,
				Mobile = !building && (info.HasTraitInfo<MobileInfo>() || info.HasTraitInfo<AircraftInfo>()),
				BaseBuilding = building && info.HasTraitInfo<BaseBuildingInfo>(),
				Deployable = !building && info.HasTraitInfo<GrantConditionOnDeployInfo>(),
				Host = info.HasTraitInfo<AttackGarrisonedInfo>(),
				RangeCells = (profile.MaxRange.Length + 1023) / 1024,
			};
			return f;
		}

		IBotUnitRoles Roles() => roles ??= player.PlayerActor.TraitsImplementing<IBotUnitRoles>().FirstEnabledTraitOrDefault();

		// ── PRIORS-CARRY balance stats (record-only) ──────────────────────────────────────────────────────────────

		// The damage warhead types the stat ledger (extract_stats.damage_warheads) counts, as loaded class names —
		// the main-warhead pick must match it exactly or the logged tag disagrees with the fitter's profiles.
		static readonly HashSet<string> LedgerDamageTypes = new(StringComparer.Ordinal)
		{
			"SpreadDamageWarhead", "HealthPercentageDamageWarhead", "AreaDamageWarhead",
			"AreaDamagePercentageWarhead", "TargetDamageWarhead",
		};

		BalanceStats Balance() => BalanceStatsCache.GetValue(world.Map.Rules, _ => BuildBalanceStats());

		BalanceStats BuildBalanceStats()
		{
			var stats = new BalanceStats();
			try
			{
				var manifest = Game.ModData.Manifest;
				var fs = Game.ModData.DefaultFileSystem;
				stats.Warheads = EngagementBalance.WarheadTable(MiniYaml.Load(fs, manifest.Weapons, world.Map.WeaponDefinitions));

				var parts = new List<string> { "mod:" + manifest.Id, "version:" + manifest.Metadata.Version, "map:" + world.Map.Uid };
				foreach (var f in manifest.Weapons)
					parts.Add("weapons:" + f + ":" + FileDigest(fs, f));
				foreach (var f in manifest.Rules)
					parts.Add("rules:" + f + ":" + FileDigest(fs, f));
				stats.Fingerprint = EngagementBalance.Fingerprint(parts);
			}
			catch (Exception e)
			{
				Log.Write("debug", "engagement balance stats unavailable: " + e.Message);
				stats.Warheads = new Dictionary<string, List<(string, string)>>();
			}

			return stats;
		}

		static string FileDigest(IReadOnlyFileSystem fs, string path)
		{
			try
			{
				using var stream = fs.Open(path);
				return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
			}
			catch
			{
				return "missing";
			}
		}

		// One unit type's delivery list: (delivery tag, resolved Versus table) per enabled armament's main warhead.
		// Weapon + armament selection mirror BotUnitProfiles.Build (W24); the main-warhead pick additionally keeps
		// the ledger's damage-type filter so the logged tag matches the fitter's `damage_warheads` argmax.
		List<(string Tag, IReadOnlyDictionary<string, int> Versus)> DeliveriesOf(BalanceStats stats, ActorInfo info)
		{
			if (stats.Deliveries.TryGetValue(info, out var list))
				return list;

			list = new List<(string, IReadOnlyDictionary<string, int>)>();
			foreach (var armament in info.TraitInfos<ArmamentInfo>().Where(a => a.EnabledByDefault))
			{
				if (armament.Weapon == null || !world.Map.Rules.Weapons.TryGetValue(armament.Weapon.ToLowerInvariant(), out var weapon))
					continue;

				var main = weapon.Warheads.OfType<DamageWarhead>()
					.Where(d => d.Damage > 0 && LedgerDamageTypes.Contains(d.GetType().Name))
					.OrderByDescending(d => d.Damage).FirstOrDefault();
				if (main == null)
					continue;

				var tag = "";
				if (stats.Warheads.TryGetValue(armament.Weapon.ToLowerInvariant(), out var refs))
					tag = EngagementBalance.WarheadTag(refs, weapon.Warheads.Select(w => w.GetType().Name).ToArray(), weapon.Warheads.IndexOf(main));

				list.Add((tag, main.Versus));
			}

			stats.Deliveries[info] = list;
			return list;
		}

		// The `balance` block for a closing engagement: touched cells = each side's delivery tags crossed with the
		// other side's armour classes, over the union of seen start/end compositions (never the truth scan).
		void FillBalance(EngagementState s, EngagementHeader h)
		{
			var stats = Balance();
			if (stats.Fingerprint.Length == 0 && stats.Warheads.Count == 0)
				return;

			// The fingerprint lands on every closing record, even a one-sided engagement that touched
			// no cells — the fitter still learns which rules produced it (fingerprint-only = legacy weight).
			h.BalanceFingerprint = stats.Fingerprint;

			var own = new HashSet<string>(StringComparer.Ordinal);
			var enemy = new HashSet<string>(StringComparer.Ordinal);
			foreach (var seen in new[] { s.SeenStart, s.SeenEnd })
			{
				if (seen == null)
					continue;
				foreach (var t in seen.OwnUnitTypes.Keys.Concat(seen.OwnDefenceTypes.Keys))
					own.Add(t);
				foreach (var t in seen.EnemyUnitTypes.Keys.Concat(seen.EnemyDefenceTypes.Keys))
					enemy.Add(t);
			}

			if (own.Count == 0 || enemy.Count == 0)
				return;

			var rules = world.Map.Rules;
			var cells = new SortedDictionary<string, int>(StringComparer.Ordinal);
			List<IReadOnlyList<(string Tag, IReadOnlyDictionary<string, int> Versus)>> Deliveries(IEnumerable<string> types) =>
				types.Where(rules.Actors.ContainsKey).Select(t => (IReadOnlyList<(string, IReadOnlyDictionary<string, int>)>)DeliveriesOf(stats, rules.Actors[t])).ToList();
			IEnumerable<string> Armours(IEnumerable<string> types) =>
				types.Where(rules.Actors.ContainsKey).Select(t => FlagsOf(rules.Actors[t]).Profile.Armor ?? "None").Distinct(StringComparer.Ordinal);

			EngagementBalance.AddCells(cells, Deliveries(own), Armours(enemy));
			EngagementBalance.AddCells(cells, Deliveries(enemy), Armours(own));

			h.BalanceVersus = cells;
		}

		// `present` = the actor was a live in-world actor at event time (the old Disposed / IsInWorld guard).
		void NoteEnemyDefence(EngagementState s, uint id, string type, bool present, int x, int y)
		{
			if (id == 0 || !present)
				return;

			var f = FlagsOf(world.Map.Rules.Actors[type]);
			if (!f.Defence || s.Defences.Any(d => d.Id == id))
				return;

			s.Defences.Add(new EngagementDefence(id, x, y, f.RangeCells, f.Value));
		}

		static void TrackBuilding(EngagementState s, uint id, bool own, UnitFlags f, EngagementHitEvent h)
		{
			var max = h.MaxHp;
			var hp = h.Dead ? 0 : Math.Min(max, h.Hp);
			if (!s.Buildings.TryGetValue(id, out var b))
				s.Buildings[id] = b = new EngagementBuilding
				{
					Own = own,
					Value = f.Value,
					MaxHp = max,
					HpStart = Math.Min(max, hp + h.Damage),
				};

			b.HpEnd = hp;
			b.Dead |= h.Dead;
		}

		// ── what the bot SAW (fog-honest) ──────────────────────────────────────────────────────────────────────────

		// Enemy actors the bot can see (or remembers as frozen buildings) within `radiusCells`: its own sight, never the live world.
		List<ScanHit> SeenScan(int cx, int cy, int radiusCells)
		{
			var hits = new List<ScanHit>();
			var centre = world.Map.CenterOfCell(new CPos(cx, cy));
			var radius = WDist.FromCells(radiusCells);
			foreach (var a in world.FindActorsInCircle(centre, radius))
			{
				if (!a.IsInWorld || a.IsDead || a.OccupiesSpace == null || a.Owner.NonCombatant || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy
					|| !a.CanBeViewedByPlayer(player)) // ENGLOG-NRE-FIX: no position
					continue;

				var f = FlagsOf(a.Info);
				if (!f.Armed)
					continue;

				hits.Add(new ScanHit(a.ActorID, a.Location.X, a.Location.Y, f));
				if (f.BaseBuilding)
					enemyBases[a.ActorID] = (a.Location.X, a.Location.Y);
			}

			var layer = player.FrozenActorLayer;
			if (layer != null)
			{
				foreach (var fa in layer.FrozenActorsInCircle(world, centre, radius, false))
				{
					if (fa.Visible || fa.Owner == null || player.RelationshipWith(fa.Owner) != PlayerRelationship.Enemy)
						continue;

					var f = FlagsOf(fa.Info);
					if (!f.Defence)
						continue;

					var cell = world.Map.CellContaining(fa.CenterPosition);
					hits.Add(new ScanHit(fa.ID, cell.X, cell.Y, f));
				}
			}

			return hits;
		}

		EngagementSeen BuildSeen(int tick, int cx, int cy, EngagementState s)
		{
			var seen = new EngagementSeen { Tick = tick };
			var r2 = EngagementConstants.RadiusCells * EngagementConstants.RadiusCells;
			var own = new Dictionary<UnitFlags, int>();
			foreach (var u in ownUnits)
			{
				if (EngagementGeometry.Dist2(u.X, u.Y, cx, cy) > r2)
					continue;

				if (u.F.Defence)
				{
					seen.OwnDefenceValue += u.F.Value;
					own[u.F] = own.GetValueOrDefault(u.F) + 1;
				}
				else if (u.F.Combat)
				{
#if CAMEO_DEV_LOGGING
					if (s != null)
						JoinHub?.Join?.Contact(player, s.Id, tick, u.Id, u.Actor?.Generation ?? -1);
#endif
					seen.OwnCommittedValue += u.F.Value;
					seen.OwnCommittedUnits++;
					if (u.Artillery)
						seen.OwnArtilleryValue += u.F.Value;
					own[u.F] = own.GetValueOrDefault(u.F) + 1;
				}
			}

			var enemy = new Dictionary<UnitFlags, int>();
			foreach (var h in SeenScan(cx, cy, EngagementConstants.RadiusCells))
			{
				if (h.F.Defence)
				{
					seen.EnemyDefenceValue += h.F.Value;
					seen.EnemyDefenceCount++;
					if (s != null && !s.Defences.Any(d => d.Id == h.Id))
						s.Defences.Add(new EngagementDefence(h.Id, h.X, h.Y, h.F.RangeCells, h.F.Value));
				}
				else if (h.F.Combat)
				{
					seen.EnemyUnitValue += h.F.Value;
					seen.EnemyUnits++;
					if (Roles()?.PrimaryRoleOf(h.F.Name) == BotUnitRole.Artillery)
						seen.EnemyArtilleryValue += h.F.Value;
				}
				else
					continue;

				enemy[h.F] = enemy.GetValueOrDefault(h.F) + 1;
			}

			var prediction = BotCombatPredictor.Predict(
				own.Select(kv => (kv.Key.Profile, kv.Value)).ToList(),
				enemy.Select(kv => (kv.Key.Profile, kv.Value)).ToList(),
				Info.UseEffectiveDamageModel);
			seen.PredictedRatioMilli = (int)Math.Round(prediction.Ratio * 1000);
			seen.PredictedOwnSurvivingPermille = (int)Math.Round(prediction.OwnSurvivingFraction * 1000);
			seen.PredictedEnemySurvivingPermille = (int)Math.Round(prediction.EnemySurvivingFraction * 1000);

			// TIER-1 (TIER1_FITTER_SPEC §2.2): the same composition as per-type counts, record-only.
			foreach (var kv in own)
				(kv.Key.Defence ? seen.OwnDefenceTypes : seen.OwnUnitTypes)[kv.Key.Name] = kv.Value;
			foreach (var kv in enemy)
				(kv.Key.Defence ? seen.EnemyDefenceTypes : seen.EnemyUnitTypes)[kv.Key.Name] = kv.Value;

			return seen;
		}

		// ── what was REAL (offline scoring only) ───────────────────────────────────────────────────────────────────

		void BeginTruth(EngagementState s, int tick, int cx, int cy)
		{
			var actors = new List<(Actor, int)>();
			s.TruthStart = OmniscientTruthScan(tick, cx, cy, actors);
			truthActors[s.Id] = actors;
		}

		void EndTruth(EngagementState s, int tick)
		{
			var actors = new List<(Actor, int)>();
			s.TruthEnd = OmniscientTruthScan(tick, s.CentroidX, s.CentroidY, actors);
			if (s.TruthStart != null && truthActors.TryGetValue(s.Id, out var start))
			{
				foreach (var (actor, value) in start)
					if (actor.Disposed || actor.IsDead || !actor.IsInWorld)
						s.TruthEnd.EnemyLossValue += value;

				truthActors.Remove(s.Id);
			}
		}

		// DESIGN §19.13 "truth block, logging only": the ONE omniscient enumeration of this module. It reads the real enemy state in
		// the radius (no visibility filter) and only the writer's offline `truth` block uses the result; no decision, field or
		// condition ever reads it back. Called at engagement start and close only, never per tick.
		EngagementTruth OmniscientTruthScan(int tick, int cx, int cy, List<(Actor, int)> actors)
		{
			var truth = new EngagementTruth { Tick = tick };
			var centre = world.Map.CenterOfCell(new CPos(cx, cy));
			foreach (var a in world.FindActorsInCircle(centre, WDist.FromCells(EngagementConstants.RadiusCells)))
			{
				if (!a.IsInWorld || a.IsDead || a.Owner.NonCombatant || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;

				var f = FlagsOf(a.Info);
				if (f.Defence)
				{
					truth.EnemyDefenceValue += f.Value;
					truth.EnemyDefenceCount++;
					truth.DefenceTypes[f.Name] = truth.DefenceTypes.GetValueOrDefault(f.Name) + 1;
				}
				else if (f.Combat)
				{
					truth.EnemyUnitValue += f.Value;
					truth.EnemyUnits++;
					truth.UnitTypes[f.Name] = truth.UnitTypes.GetValueOrDefault(f.Name) + 1;
				}
				else
					continue;

				truth.FactionValue[a.Owner.Faction.InternalName] = truth.FactionValue.GetValueOrDefault(a.Owner.Faction.InternalName) + f.Value;
				truth.Owners.TryAdd(a.Owner.Faction.InternalName, a.Owner);
				actors.Add((a, f.Value));
			}

			return truth;
		}

		// ── the records ────────────────────────────────────────────────────────────────────────────────────────────

		void Close(EngagementState s, int tick, string reason)
		{
			s.SeenEnd = BuildSeen(tick, s.CentroidX, s.CentroidY, null);
			s.SeenEnd.ArmyDistCells = ArmyCentroid(out var ax, out var ay, out _, out _) ? EngagementGeometry.DistCells(ax, ay, s.CentroidX, s.CentroidY) : -1;
			EndTruth(s, tick);

			var gameUid = world.LobbyInfo.GlobalSettings.GameUid;
			if (string.IsNullOrEmpty(gameUid))
				gameUid = sink.FallbackGameUid ?? "";

			var distOwn = NearestCells(ownBases, s.CentroidX, s.CentroidY);
			var distEnemy = NearestCells(enemyBases.Values.Select(v => (v.X, v.Y)), s.CentroidX, s.CentroidY);
			var kind = EngagementRecord.KindOf(distOwn, distEnemy);

			var (owner, enemyFaction) = DominantEnemy(s);
			var header = new EngagementHeader
			{
				GameUid = gameUid,
				MapUid = world.Map.Uid,
				Player = AiMatchLogWriter.SeatKey(world, player),
				BotType = player.BotType ?? "",
				Faction = player.Faction.InternalName,
				Personality = PersonalityNow(),
				CloseReason = reason,
				EndTick = tick,
				EnemyFaction = enemyFaction,
				EnemyFactionPublic = BotFactionView.PublicFactionOf(owner) != "",
				DistOwnBase = distOwn,
				DistEnemyBase = distEnemy,
				OwnBaseX = ownBases.Count > 0 ? NearestOf(ownBases, s.CentroidX, s.CentroidY).X : -1,
				OwnBaseY = ownBases.Count > 0 ? NearestOf(ownBases, s.CentroidX, s.CentroidY).Y : -1,
				Kind = kind,
				DirectorPhase = player.PlayerActor.TraitsImplementing<IBotDirector>().FirstEnabledTraitOrDefault()?.DirectorPhase.ToString().ToLowerInvariant() ?? "",
				DirectorTension = player.PlayerActor.TraitsImplementing<IBotDirector>().FirstEnabledTraitOrDefault()?.DirectorTension ?? -1,
				Urgency = player.PlayerActor.TraitOrDefault<MasterAiBotModule>()?.Situation?.Urgency.ToString().ToLowerInvariant() ?? "",
			};

			// Tier-3 (fleet orders 2026-10-03): which frozen bandit arms produced this fight — record-only attribution.
			var bandit = player.PlayerActor.TraitsImplementing<PlanBanditBotModule>().FirstEnabledTraitOrDefault()?.Snapshot;
			if (bandit != null)
			{
				header.BanditScope = bandit.Scope;
				header.BanditPersonalityArm = bandit.PersonalityArm;
				header.BanditPlanArm = bandit.PlanArm;
				header.BanditArmed = bandit.ArmedModules;
			}

			int totalMilli;
			bool isSkirmish;
			if (world.WorldActor.TraitOrDefault<OpenRA.Mods.CA.Traits.CameoLogHub>()?.Sink.Enabled == true)
			{
				FillBalance(s, header);
				sink.Append(EngagementRecord.BuildEngagement(header, s, out totalMilli, out isSkirmish));
				if (s.Garrisons != null) // MATCH_LOG_ROWS_01
					foreach (var g in s.Garrisons.Values)
						sink.Append(EngagementRecord.BuildGarrison(header, s, g));
			}
			else
				EngagementRecord.ScoreOnly(header, s, out totalMilli, out isSkirmish);
			if (!isSkirmish)
			{
				RunningTotalMilli += totalMilli;
				ClosedEngagementCount++;
			}
		}

		// TIER-1 (TIER1_FITTER_SPEC §2.2): the enemy participant with the most committed value at the
		// fight's real start (offline field; falls back to the end scan when the start scan is missing).
		static (OpenRA.Player Owner, string Faction) DominantEnemy(EngagementState s)
		{
			var t = s.TruthStart ?? s.TruthEnd;
			if (t == null || t.FactionValue.Count == 0)
				return (null, "");

			var faction = t.FactionValue
				.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
				.First().Key;
			t.Owners.TryGetValue(faction, out var owner);
			return (owner, faction);
		}

		void WritePosture(int tick)
		{
			var logging = world.WorldActor.TraitOrDefault<OpenRA.Mods.CA.Traits.CameoLogHub>()?.Sink.Enabled == true;

			if (!ArmyCentroid(out var ax, out var ay, out var units, out var value))
				return;

			long dispersion = 0;
			var idle = 0;
			foreach (var u in ownUnits)
			{
				if (!u.F.Mobile || !u.F.Combat)
					continue;

				dispersion += EngagementGeometry.DistCells(u.X, u.Y, ax, ay);
				if (u.Actor.IsIdle)
					idle++;
			}

			var underAttack = -1;
			foreach (var b in buildingsUnderAttack.Values)
			{
				var d = EngagementGeometry.DistCells(ax, ay, b.X, b.Y);
				if (underAttack < 0 || d < underAttack)
					underAttack = d;
			}

			var enemyArmy = -1;
			foreach (var h in SeenScan(ax, ay, EngagementConstants.PostureSeenRadiusCells))
			{
				if (!h.F.Combat)
					continue;

				var d = EngagementGeometry.DistCells(ax, ay, h.X, h.Y);
				if (enemyArmy < 0 || d < enemyArmy)
					enemyArmy = d;
			}

			// The SeenScan above feeds decision state (enemyBases, Close, InMatchAdapt) and runs with the sink off; only the posture record below is gated.
				if (!logging)
					return;

				// AI_ARCHITECTURE 12.29: the staging point, read-only via IBotArmyStaging (null when no provider / no plan yet).
			string stagingCell = null;
			var stagingDist = -1;
			var staging = player.PlayerActor.TraitsImplementing<IBotArmyStaging>().FirstOrDefault();
			var stagingPoint = staging?.PrimaryStagingCell;
			if (stagingPoint != null)
			{
				stagingCell = stagingPoint.Value.X + "," + stagingPoint.Value.Y;
				stagingDist = EngagementGeometry.DistCells(ax, ay, stagingPoint.Value.X, stagingPoint.Value.Y);
			}

			var gameUid = world.LobbyInfo.GlobalSettings.GameUid;
			if (string.IsNullOrEmpty(gameUid))
				gameUid = sink.FallbackGameUid ?? "";

			sink.Append(EngagementRecord.BuildPosture(new EngagementHeader
			{
				GameUid = gameUid,
				MapUid = world.Map.Uid,
				Player = AiMatchLogWriter.SeatKey(world, player),
				BotType = player.BotType ?? "",
				Faction = player.Faction.InternalName,
				Personality = PersonalityNow(),
				EndTick = tick,
			}, postureCount++, ax, ay, units, value, NearestCells(ownBases, ax, ay), underAttack,
				(int)(dispersion / Math.Max(1, units)), enemyArmy, 1000 * idle / Math.Max(1, units), stagingCell, stagingDist));
		}

		string PersonalityNow() =>
			player.PlayerActor.TraitOrDefault<BotPersonalityController>()?.CurrentPersonality
				?? player.PlayerActor.TraitOrDefault<AiMatchLogRecorder>()?.CurrentPersonality ?? "";

		static (int X, int Y) NearestOf(IEnumerable<(int X, int Y)> cells, int x, int y)
		{
			var best = (X: -1, Y: -1);
			var bestDist = long.MaxValue;
			foreach (var c in cells)
			{
				var d = EngagementGeometry.Dist2(x, y, c.X, c.Y);
				if (d < bestDist)
				{
					bestDist = d;
					best = c;
				}
			}

			return best;
		}

		static int NearestCells(IEnumerable<(int X, int Y)> cells, int x, int y)
		{
			var n = NearestOf(cells, x, y);
			return n.X < 0 ? -1 : EngagementGeometry.DistCells(x, y, n.X, n.Y);
		}
	}

	/// <summary>The identity and context half of an engagement or posture line (everything not derived from the fight itself).</summary>
	public sealed class EngagementHeader
	{
		public string GameUid, MapUid, Player, BotType, Faction, Personality, CloseReason = "", Kind = "field", DirectorPhase = "", Urgency = "";
		public string BanditScope = "", BanditPersonalityArm = "", BanditPlanArm = "", BanditArmed = "";
		public string EnemyFaction = "";
		public bool EnemyFactionPublic;
		public int EndTick, DistOwnBase = -1, DistEnemyBase = -1, DirectorTension = -1, OwnBaseX = -1, OwnBaseY = -1;

		// PRIORS-CARRY: the rules fingerprint and the touched delivery-tag x armour-class Versus cells ("Tag|Armor" -> percent).
		public string BalanceFingerprint = "";
		public SortedDictionary<string, int> BalanceVersus;
	}

	/// <summary>Builds the JSON lines (schema engagement/2). Pure, so the emitter's separators are unit-tested.</summary>
	public static class EngagementRecord
	{
		public const string Schema = "engagement/2";

		public static string KindOf(int distOwnBase, int distEnemyBase)
		{
			if (distOwnBase >= 0 && distOwnBase <= EngagementConstants.OwnBaseRadiusCells)
				return "defend";
			if (distEnemyBase >= 0 && distEnemyBase <= EngagementConstants.EnemyBaseRadiusCells)
				return "attack";
			return "field";
		}

		public static string BuildEngagement(EngagementHeader h, EngagementState s)
		{
			return BuildEngagement(h, s, out _, out _);
		}

		// Same inputs and arithmetic as BuildEngagement, without constructing a JSON record.
		public static void ScoreOnly(EngagementHeader h, EngagementState s, out int totalMilli, out bool isSkirmish)
		{
			var ownBuildings = s.Buildings.Values.Where(b => b.Own).ToList();
			var enemyBuildings = s.Buildings.Values.Where(b => !b.Own).ToList();
			var ownBuildingLossMilli = EngagementScore.BuildingsLoss(ownBuildings.Select(b => (b.Value, EngagementScore.HpLost(b.HpStart, b.HpEnd, b.MaxHp), b.Dead)).ToList());
			var enemyBuildingLossMilli = EngagementScore.BuildingsLoss(enemyBuildings.Select(b => (b.Value, EngagementScore.HpLost(b.HpStart, b.HpEnd, b.MaxHp), b.Dead)).ToList());
			var ownBuildingValueLost = ownBuildings.Where(b => b.Dead).Sum(b => b.Value);
			var lost = s.OwnLostUnitValue + ownBuildingValueLost;
			var killed = s.EnemyKilledValue;
			isSkirmish = lost + killed < EngagementConstants.MinValueTraded || s.Deaths < EngagementConstants.MinDeaths;
			var seen = s.SeenStart ?? new EngagementSeen();
			var ownStart = seen.OwnCommittedValue + seen.OwnDefenceValue;
			var enemyStart = seen.EnemyUnitValue + seen.EnemyDefenceValue;
			var trade = EngagementScore.Trade(killed, lost);
			var predicted = EngagementScore.PredictedTrade(ownStart, enemyStart, seen.PredictedOwnSurvivingPermille, seen.PredictedEnemySurvivingPermille);
			var vsPrediction = EngagementScore.VsPrediction(trade, predicted);
			var objective = EngagementScore.Objective(h.Kind, ownBuildingLossMilli, enemyBuildingLossMilli, ownBuildings.Count > 0, enemyBuildings.Count > 0);
			totalMilli = EngagementScore.Total(trade, vsPrediction, objective);
		}

		public static string BuildEngagement(EngagementHeader h, EngagementState s, out int totalMilli, out bool isSkirmish)
		{
			var ownBuildings = s.Buildings.Values.Where(b => b.Own).ToList();
			var enemyBuildings = s.Buildings.Values.Where(b => !b.Own).ToList();
			var ownBuildingLossMilli = EngagementScore.BuildingsLoss(ownBuildings.Select(b => (b.Value, EngagementScore.HpLost(b.HpStart, b.HpEnd, b.MaxHp), b.Dead)).ToList());
			var enemyBuildingLossMilli = EngagementScore.BuildingsLoss(enemyBuildings.Select(b => (b.Value, EngagementScore.HpLost(b.HpStart, b.HpEnd, b.MaxHp), b.Dead)).ToList());
			var ownBuildingValueLost = ownBuildings.Where(b => b.Dead).Sum(b => b.Value);

			var lost = s.OwnLostUnitValue + ownBuildingValueLost;
			var killed = s.EnemyKilledValue;
			var skirmish = lost + killed < EngagementConstants.MinValueTraded || s.Deaths < EngagementConstants.MinDeaths;

			var seen = s.SeenStart ?? new EngagementSeen();
			var ownStart = seen.OwnCommittedValue + seen.OwnDefenceValue;
			var enemyStart = seen.EnemyUnitValue + seen.EnemyDefenceValue;
			var trade = EngagementScore.Trade(killed, lost);
			var predicted = EngagementScore.PredictedTrade(ownStart, enemyStart, seen.PredictedOwnSurvivingPermille, seen.PredictedEnemySurvivingPermille);
			var vsPrediction = EngagementScore.VsPrediction(trade, predicted);
			var objective = EngagementScore.Objective(h.Kind, ownBuildingLossMilli, enemyBuildingLossMilli, ownBuildings.Count > 0, enemyBuildings.Count > 0);
			var total = EngagementScore.Total(trade, vsPrediction, objective);

			var defenceBefore = s.DefenceKilledBeforeDirectEntry >= 0 ? s.DefenceKilledBeforeDirectEntry : s.EnemyKilledDefenceValue;
			var suicide = (int)(1000L * s.IntoDefencesValue / Math.Max(1, s.EnemyKilledDefenceValue));
			var angle = -1;
			if (s.Defences.Count > 0 && h.OwnBaseX >= 0)
			{
				long dx = 0, dy = 0;
				foreach (var d in s.Defences) { dx += d.X; dy += d.Y; }
				dx /= s.Defences.Count;
				dy /= s.Defences.Count;
				angle = EngagementGeometry.AngleDegrees(s.ApproachDx, s.ApproachDy, dx - h.OwnBaseX, dy - h.OwnBaseY);
			}

			var b = new StringBuilder();
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "schema", Schema, true);
			AiMatchLogWriter.AppendString(b, "record", "engagement");
			AiMatchLogWriter.AppendString(b, "game_uid", h.GameUid);
			AiMatchLogWriter.AppendString(b, "record_id", h.GameUid + "|" + h.Player + "|" + s.Id);
			AiMatchLogWriter.AppendString(b, "map_uid", h.MapUid);
			AiMatchLogWriter.AppendString(b, "seat", h.Player);
			AiMatchLogWriter.AppendString(b, "bot_type", h.BotType);
			AiMatchLogWriter.AppendString(b, "faction", h.Faction);
			AiMatchLogWriter.AppendString(b, "personality", h.Personality);
			if (h.BanditScope.Length > 0 || h.BanditPersonalityArm.Length > 0 || h.BanditPlanArm.Length > 0)
			{
				AiMatchLogWriter.AppendObjectPropertyStart(b, "bandit");
				AiMatchLogWriter.AppendString(b, "scope", h.BanditScope, true);
				AiMatchLogWriter.AppendString(b, "personality_arm", h.BanditPersonalityArm);
				AiMatchLogWriter.AppendString(b, "plan_arm", h.BanditPlanArm);
				AiMatchLogWriter.AppendString(b, "armed", h.BanditArmed.Length > 0 ? h.BanditArmed : "none");
				b.Append('}');
			}

			// PRIORS-CARRY: additive stats block — old logs without it stay valid and are downweighted by the fitter.
			// A fingerprint-only record (no `versus` key) is the contract's legacy-weight path; an empty
			// `versus:{}` would be ambiguous, so the key is omitted rather than emitted empty.
			if (h.BalanceFingerprint.Length > 0 || (h.BalanceVersus?.Count ?? 0) > 0)
			{
				AiMatchLogWriter.AppendObjectPropertyStart(b, "balance");
				AiMatchLogWriter.AppendString(b, "fingerprint", h.BalanceFingerprint, true);
				if ((h.BalanceVersus?.Count ?? 0) > 0)
				{
					AiMatchLogWriter.AppendObjectPropertyStart(b, "versus");
					var versusFirst = true;
					foreach (var kv in h.BalanceVersus)
					{
						AiMatchLogWriter.AppendNumber(b, kv.Key, kv.Value, versusFirst);
						versusFirst = false;
					}

					b.Append('}');
				}

				b.Append('}');
			}

			AiMatchLogWriter.AppendString(b, "enemy_faction", h.EnemyFaction);
			AiMatchLogWriter.AppendBoolean(b, "enemy_faction_public", h.EnemyFactionPublic);
			AiMatchLogWriter.AppendNumber(b, "engagement_id", s.Id);
			AiMatchLogWriter.AppendNumber(b, "start_tick", s.StartTick);
			AiMatchLogWriter.AppendNumber(b, "end_tick", h.EndTick);
			AiMatchLogWriter.AppendNumber(b, "duration_ticks", Math.Max(0, h.EndTick - s.StartTick));
			AiMatchLogWriter.AppendString(b, "close_reason", h.CloseReason);
			AiMatchLogWriter.AppendString(b, "centroid", s.CentroidX + "," + s.CentroidY);
			AiMatchLogWriter.AppendString(b, "kind", h.Kind);
			AiMatchLogWriter.AppendBoolean(b, "skirmish", skirmish);
			AiMatchLogWriter.AppendString(b, "victim_role", s.VictimRole); // MATCH_LOG_ROWS_01, "" = not measured

			AiMatchLogWriter.AppendObjectPropertyStart(b, "context");
			AiMatchLogWriter.AppendNumber(b, "dist_own_base", h.DistOwnBase, true);
			AiMatchLogWriter.AppendNumber(b, "dist_enemy_base", h.DistEnemyBase);
			AiMatchLogWriter.AppendString(b, "director_phase", h.DirectorPhase);
			AiMatchLogWriter.AppendNumber(b, "director_tension", h.DirectorTension);
			AiMatchLogWriter.AppendString(b, "urgency", h.Urgency);
			b.Append('}');

			AiMatchLogWriter.AppendObjectPropertyStart(b, "seen");
			AiMatchLogWriter.AppendString(b, "predicted_method", "lanchester_predictor", true);
			AppendSeen(b, "start", s.SeenStart);
			AppendSeen(b, "end", s.SeenEnd);
			b.Append('}');

			if (h.Kind == "defend" || s.VictimRole == "harvester") // MATCH_LOG_ROWS_01: a harvester hit away from the base gets its answer time too
			{
				AiMatchLogWriter.AppendObjectPropertyStart(b, "response");
				AiMatchLogWriter.AppendNumber(b, "first_own_hurt_tick", s.FirstOwnHurtTick, true);
				AiMatchLogWriter.AppendNumber(b, "first_own_mobile_dealt_tick", s.FirstOwnMobileDealtTick);
				AiMatchLogWriter.AppendNumber(b, "response_ticks", s.FirstOwnHurtTick >= 0 && s.FirstOwnMobileDealtTick >= 0
					? Math.Max(0, s.FirstOwnMobileDealtTick - s.FirstOwnHurtTick) : -1);
				AiMatchLogWriter.AppendNumber(b, "army_dist_at_start_cells", s.ArmyDistAtStartCells);
				b.Append('}');
			}

			AiMatchLogWriter.AppendObjectPropertyStart(b, "tactics");
			AiMatchLogWriter.AppendNumber(b, "approach_angle_deg", angle, true);
			AiMatchLogWriter.AppendNumber(b, "approach_units", s.ApproachUnits);
			AiMatchLogWriter.AppendBoolean(b, "artillery_first", defenceBefore > 0);
			AiMatchLogWriter.AppendNumber(b, "defence_killed_before_direct_entry", defenceBefore);
			AiMatchLogWriter.AppendNumber(b, "into_defences_value", s.IntoDefencesValue);
			AiMatchLogWriter.AppendNumber(b, "suicide_index_milli", suicide);
			AiMatchLogWriter.AppendNumber(b, "defence_points", s.Defences.Count);
			AiMatchLogWriter.AppendNumber(b, "own_hurt_events", s.OwnHurtEvents);
			AiMatchLogWriter.AppendNumber(b, "own_dealt_events", s.OwnDealtEvents);

			// MATCH_LOG_ROWS_01 (DEV log only); -1 = not measured.
			AiMatchLogWriter.AppendNumber(b, "own_harvester_hurt_events", s.OwnHarvesterHurtEvents);
			AiMatchLogWriter.AppendNumber(b, "deployable_units", s.DeployableUnits);
			AiMatchLogWriter.AppendNumber(b, "deployed_units", s.DeployedUnits);
			AiMatchLogWriter.AppendNumber(b, "direction_flips", s.Motion?.DirectionFlips ?? -1);
			AiMatchLogWriter.AppendNumber(b, "pursuit_cells_max", s.Motion?.PursuitCellsMax ?? -1);
			AiMatchLogWriter.AppendNumber(b, "targets_damaged", s.TargetHp?.Count ?? -1);
			AiMatchLogWriter.AppendNumber(b, "targets_killed", s.EnemyKilledUnits + s.EnemyKilledDefences + s.EnemyBuildingsKilled + s.EnemyHarvestersKilled);
			AiMatchLogWriter.AppendNumber(b, "overkill_milli", s.TargetHp == null ? -1 : EngagementDetail.OverkillMilli(s.OverkillDamage, s.DealtDamage));
			b.Append('}');

			AiMatchLogWriter.AppendObjectPropertyStart(b, "outcome");
			AiMatchLogWriter.AppendNumber(b, "own_lost_value", lost, true);
			AiMatchLogWriter.AppendNumber(b, "own_lost_unit_value", s.OwnLostUnitValue);
			AiMatchLogWriter.AppendNumber(b, "own_lost_units", s.OwnLostUnits);
			AiMatchLogWriter.AppendNumber(b, "own_lost_building_value", ownBuildingValueLost);
			AiMatchLogWriter.AppendNumber(b, "own_buildings_lost", s.OwnBuildingsLost);
			AiMatchLogWriter.AppendNumber(b, "enemy_killed_value", killed);
			AiMatchLogWriter.AppendNumber(b, "enemy_killed_unit_value", s.EnemyKilledUnitValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_killed_units", s.EnemyKilledUnits);
			AiMatchLogWriter.AppendNumber(b, "enemy_killed_defence_value", s.EnemyKilledDefenceValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_killed_defences", s.EnemyKilledDefences);
			AiMatchLogWriter.AppendNumber(b, "enemy_killed_building_value", s.EnemyKilledBuildingValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_buildings_killed", s.EnemyBuildingsKilled);
			AiMatchLogWriter.AppendNumber(b, "enemy_killed_harvester_value", s.EnemyKilledHarvesterValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_harvesters_killed", s.EnemyHarvestersKilled);
			AiMatchLogWriter.AppendObjectPropertyStart(b, "own_lost_by_role");
			var first = true;
			foreach (var kv in s.LostByRole)
			{
				AiMatchLogWriter.AppendNumber(b, kv.Key, kv.Value, first);
				first = false;
			}

			b.Append("}}");

			AiMatchLogWriter.AppendObjectPropertyStart(b, "truth");
			AppendTruth(b, "start", s.TruthStart, true);
			AppendTruth(b, "end", s.TruthEnd, false);
			AiMatchLogWriter.AppendNumber(b, "enemy_loss_value", s.TruthEnd?.EnemyLossValue ?? 0);
			b.Append('}');

			AiMatchLogWriter.AppendObjectPropertyStart(b, "score");
			AiMatchLogWriter.AppendNumber(b, "trade_milli", trade, true);
			AiMatchLogWriter.AppendNumber(b, "predicted_trade_milli", predicted);
			AiMatchLogWriter.AppendNumber(b, "vs_prediction_milli", vsPrediction);
			AiMatchLogWriter.AppendNumber(b, "own_building_loss_milli", ownBuildingLossMilli);
			AiMatchLogWriter.AppendNumber(b, "enemy_building_loss_milli", enemyBuildingLossMilli);
			AiMatchLogWriter.AppendNumber(b, "objective_milli", objective);
			AiMatchLogWriter.AppendNumber(b, "total_milli", total);
			b.Append("}}\n");
			totalMilli = total;
			isSkirmish = skirmish;
			return b.ToString();
		}

		static void AppendSeen(StringBuilder b, string name, EngagementSeen seen)
		{
			seen ??= new EngagementSeen();
			AiMatchLogWriter.AppendObjectPropertyStart(b, name);
			AiMatchLogWriter.AppendNumber(b, "tick", seen.Tick, true);
			AiMatchLogWriter.AppendNumber(b, "own_committed_value", seen.OwnCommittedValue);
			AiMatchLogWriter.AppendNumber(b, "own_committed_units", seen.OwnCommittedUnits);
			AiMatchLogWriter.AppendNumber(b, "own_defence_value", seen.OwnDefenceValue);
			AiMatchLogWriter.AppendNumber(b, "own_artillery_value", seen.OwnArtilleryValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_unit_value", seen.EnemyUnitValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_units", seen.EnemyUnits);
			AiMatchLogWriter.AppendNumber(b, "enemy_defence_value", seen.EnemyDefenceValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_defence_count", seen.EnemyDefenceCount);
			AiMatchLogWriter.AppendNumber(b, "enemy_artillery_value", seen.EnemyArtilleryValue);
			AiMatchLogWriter.AppendNumber(b, "predicted_ratio_milli", seen.PredictedRatioMilli);
			AiMatchLogWriter.AppendNumber(b, "predicted_own_surviving_permille", seen.PredictedOwnSurvivingPermille);
			AiMatchLogWriter.AppendNumber(b, "predicted_enemy_surviving_permille", seen.PredictedEnemySurvivingPermille);
			AiMatchLogWriter.AppendNumber(b, "army_dist_cells", seen.ArmyDistCells);

			// TIER-1 composition (TIER1_FITTER_SPEC §2.2): per-type counts, keys already sorted.
			AiMatchLogWriter.AppendObjectPropertyStart(b, "composition");
			AppendTypeMap(b, "own_units", seen.OwnUnitTypes, true);
			AppendTypeMap(b, "own_defences", seen.OwnDefenceTypes);
			AppendTypeMap(b, "enemy_units", seen.EnemyUnitTypes);
			AppendTypeMap(b, "enemy_defences", seen.EnemyDefenceTypes);
			b.Append('}');
			b.Append('}');
		}

		static void AppendTruth(StringBuilder b, string name, EngagementTruth truth, bool first)
		{
			truth ??= new EngagementTruth();
			AiMatchLogWriter.AppendObjectPropertyStart(b, name, first);
			AiMatchLogWriter.AppendNumber(b, "tick", truth.Tick, true);
			AiMatchLogWriter.AppendNumber(b, "enemy_unit_value", truth.EnemyUnitValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_units", truth.EnemyUnits);
			AiMatchLogWriter.AppendNumber(b, "enemy_defence_value", truth.EnemyDefenceValue);
			AiMatchLogWriter.AppendNumber(b, "enemy_defence_count", truth.EnemyDefenceCount);
			AiMatchLogWriter.AppendObjectPropertyStart(b, "composition");
			AppendTypeMap(b, "units", truth.UnitTypes, true);
			AppendTypeMap(b, "defences", truth.DefenceTypes);
			b.Append('}');
			b.Append('}');
		}

		static void AppendTypeMap(StringBuilder b, string name, SortedDictionary<string, int> types, bool first = false)
		{
			AiMatchLogWriter.AppendObjectPropertyStart(b, name, first);
			var innerFirst = true;
			foreach (var kv in types)
			{
				AiMatchLogWriter.AppendNumber(b, kv.Key, kv.Value, innerFirst);
				innerFirst = false;
			}

			b.Append('}');
		}

		// MATCH_LOG_ROWS_01 (DEV log only). The four lists hold one number per side of the base, in EngagementDetail.Sector order
		// (east, south-east, south, south-west, west, north-west, north, north-east).
		public static string BuildCover(EngagementHeader h, int index, int bases, int[] defenceValue, int[] defenceCount, int[] enemyHits, int[] lastHitTick)
		{
			var b = new StringBuilder();
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "schema", Schema, true);
			AiMatchLogWriter.AppendString(b, "record", "defence_cover");
			AiMatchLogWriter.AppendString(b, "game_uid", h.GameUid);
			AiMatchLogWriter.AppendString(b, "record_id", h.GameUid + "|" + h.Player + "|c" + index);
			AiMatchLogWriter.AppendString(b, "map_uid", h.MapUid);
			AiMatchLogWriter.AppendString(b, "seat", h.Player);
			AiMatchLogWriter.AppendString(b, "bot_type", h.BotType);
			AiMatchLogWriter.AppendString(b, "faction", h.Faction);
			AiMatchLogWriter.AppendString(b, "personality", h.Personality);
			AiMatchLogWriter.AppendNumber(b, "tick", h.EndTick);
			AiMatchLogWriter.AppendNumber(b, "bases", bases);
			AiMatchLogWriter.AppendNumber(b, "radius_cells", EngagementDetail.CoverRadiusCells);
			AiMatchLogWriter.AppendString(b, "defence_value", EngagementDetail.Join(defenceValue));
			AiMatchLogWriter.AppendString(b, "defence_count", EngagementDetail.Join(defenceCount));
			AiMatchLogWriter.AppendString(b, "enemy_hits", EngagementDetail.Join(enemyHits));
			AiMatchLogWriter.AppendString(b, "last_hit_tick", EngagementDetail.Join(lastHitTick));
			b.Append("}\n");
			return b.ToString();
		}

		// MATCH_LOG_ROWS_01 (DEV log only): one line per own actor with fire ports that held passengers in a closed fight (R54).
		// passengers_fired below passengers = soldiers inside that never shot; stationed below passengers = soldiers without a port.
		public static string BuildGarrison(EngagementHeader h, EngagementState s, EngagementGarrison g)
		{
			var b = new StringBuilder();
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "schema", Schema, true);
			AiMatchLogWriter.AppendString(b, "record", "garrison_fire");
			AiMatchLogWriter.AppendString(b, "game_uid", h.GameUid);
			AiMatchLogWriter.AppendString(b, "record_id", h.GameUid + "|" + h.Player + "|" + s.Id + "|g" + g.Id);
			AiMatchLogWriter.AppendString(b, "map_uid", h.MapUid);
			AiMatchLogWriter.AppendString(b, "seat", h.Player);
			AiMatchLogWriter.AppendString(b, "faction", h.Faction);
			AiMatchLogWriter.AppendNumber(b, "tick", h.EndTick);
			AiMatchLogWriter.AppendNumber(b, "engagement_id", s.Id);
			AiMatchLogWriter.AppendNumber(b, "start_tick", s.StartTick);
			AiMatchLogWriter.AppendString(b, "kind", h.Kind);
			AiMatchLogWriter.AppendString(b, "actor", g.Name);
			AiMatchLogWriter.AppendNumber(b, "actor_id", (long)g.Id);
			AiMatchLogWriter.AppendString(b, "cell", g.X + "," + g.Y);
			AiMatchLogWriter.AppendNumber(b, "passengers", g.Passengers);
			AiMatchLogWriter.AppendNumber(b, "fire_ports", g.Ports);
			AiMatchLogWriter.AppendNumber(b, "stationed", g.Stationed);
			AiMatchLogWriter.AppendNumber(b, "passengers_fired", g.Fired.Count);
			b.Append("}\n");
			return b.ToString();
		}

		public static string BuildPosture(EngagementHeader h, int index, int armyX, int armyY, int units, int value, int distOwnBase,
			int distUnderAttack, int dispersionCells, int distEnemyArmy, int idleShareMilli, string stagingCell, int stagingDist)
		{
			var b = new StringBuilder();
			AiMatchLogWriter.AppendObjectStart(b);
			AiMatchLogWriter.AppendString(b, "schema", Schema, true);
			AiMatchLogWriter.AppendString(b, "record", "posture");
			AiMatchLogWriter.AppendString(b, "game_uid", h.GameUid);
			AiMatchLogWriter.AppendString(b, "record_id", h.GameUid + "|" + h.Player + "|p" + index);
			AiMatchLogWriter.AppendString(b, "map_uid", h.MapUid);
			AiMatchLogWriter.AppendString(b, "seat", h.Player);
			AiMatchLogWriter.AppendString(b, "bot_type", h.BotType);
			AiMatchLogWriter.AppendString(b, "faction", h.Faction);
			AiMatchLogWriter.AppendString(b, "personality", h.Personality);
			AiMatchLogWriter.AppendNumber(b, "tick", h.EndTick);
			AiMatchLogWriter.AppendString(b, "army_centroid", armyX + "," + armyY);
			AiMatchLogWriter.AppendNumber(b, "army_units", units);
			AiMatchLogWriter.AppendNumber(b, "army_value", value);
			AiMatchLogWriter.AppendNumber(b, "dist_own_base", distOwnBase);
			AiMatchLogWriter.AppendNumber(b, "dist_building_under_attack", distUnderAttack);
			AiMatchLogWriter.AppendNumber(b, "dispersion_cells", dispersionCells);
			AiMatchLogWriter.AppendNumber(b, "dist_seen_enemy_army", distEnemyArmy);
			AiMatchLogWriter.AppendNumber(b, "idle_share_milli", idleShareMilli);
			b.Append(",\"staging_cell\":").Append(stagingCell == null ? "null" : "\"" + stagingCell + "\"");
			b.Append(",\"army_to_staging_cells\":").Append(stagingCell == null ? "null" : stagingDist.ToString(System.Globalization.CultureInfo.InvariantCulture));
			b.Append("}\n");
			return b.ToString();
		}
	}
}
