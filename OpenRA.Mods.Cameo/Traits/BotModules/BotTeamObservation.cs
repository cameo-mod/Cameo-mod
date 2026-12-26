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

using System.Collections.Generic;
using OpenRA.Graphics;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// PERF_LATE_11 (TEAM-CLOAK-SCAN-01): the cloak detectors one team pass can meet, listed once per pass. The engine's Cloak.IsVisible walks every DetectCloaked actor of the world for each
	/// (cloaked enemy, member) pair; late in a 6v6 that was most of the pass. The same facts are read here once per detector: in the world, allied with the member, a shared detection type,
	/// within the live range (a disabled detector has range 0, as in the engine). Nothing moves inside a pass, so the answers are the same. Holds plain values only, never an actor, and is
	/// emptied at the end of every pass.
	/// </summary>
	internal sealed class CloakDetectorList
	{
		readonly List<(WPos Pos, long RangeSquared, BitSet<DetectionType> Types, ulong Members)> detectors = new();

		public int Count => detectors.Count;

		public void Clear() => detectors.Clear();

		/// <summary>Adds one detector. <paramref name="members"/> = the members its owner is allied with; a detector outside the world or allied with no member can never answer.</summary>
		public void Add(bool inWorld, WPos pos, long rangeSquared, BitSet<DetectionType> types, ulong members)
		{
			if (inWorld && members != 0)
				detectors.Add((pos, rangeSquared, types, members));
		}

		/// <summary>The <paramref name="wanted"/> members who see through one closed cloak: the ones its owner is allied with, and the ones with a detector in reach.</summary>
		public ulong SeenBy(WPos pos, BitSet<DetectionType> types, ulong ownerAllies, ulong wanted)
		{
			var open = wanted & ownerAllies;
			var closed = wanted & ~open;
			return closed == 0 ? open : open | DetectedBy(pos, types, closed);
		}

		/// <summary>Which of the <paramref name="wanted"/> members detect a cloaked actor at <paramref name="pos"/>. Stops as soon as all of them do.</summary>
		ulong DetectedBy(WPos pos, BitSet<DetectionType> types, ulong wanted)
		{
			var found = 0UL;
			foreach (var d in detectors)
			{
				if ((d.Members & wanted & ~found) == 0 || !types.Overlaps(d.Types) || (pos - d.Pos).LengthSquared > d.RangeSquared)
					continue;

				found |= d.Members & wanted;
				if (found == wanted)
					break;
			}

			return found;
		}
	}

	/// <summary>
	/// BOT-WORLD-MODEL-01 step 4: one visible-enemy scan per team. The members are the registered bots of one TeamBrain team, in ordinal order of their internal
	/// names (the bit of a member is its place in that order, fixed once every bot has loaded). A pass walks the world once, in actor-id order, and keeps the
	/// enemies at least one living member can view, each with the mask of the members that can. The pass is idempotent per world tick: whichever member reads first
	/// in a tick runs it, so the result never depends on which bot's modules tick first. Unsynced like every bot module (read and written only from bot ticks).
	///
	/// S23 ruling item 5 (BWM step 4):
	/// (a) The group is not a visibility claim. Every bit of the mask is that member's OWN <c>CanBeViewedByPlayer</c> (the call the old per-bot walks made), so what a bot sees through the
	///     board is exactly what it saw before whatever the group is. The group (TeamBrain: the player and its allied combatants by <c>IsAlliedWith</c>, the Ally relation that
	///     RevealsShroud.ValidRelationships defaults to, not the lobby team id) only decides who shares one scan. Enemy owners are re-read from every living member each pass, so an
	///     alliance that changes mid-game changes the cost of sharing, never a bot's answer.
	/// (b) Same-tick staleness is a declared, bot-only deviation: the pass runs at the first read of a tick, so a member that reads later in the same tick sees visibility as of that
	///     moment (at most one tick old, fog honest). It depends only on bot tick order, writes nothing the simulation reads, and the bot modules are unsynced.
	/// (c) The pass has its own SIM-AGG span (SimPass.BotModule, TeamVisibleBoard) and a bounded work budget: at most <see cref="PassBudgetCalls"/> visibility calls per tick.
	/// (d) A pass is all or nothing. It publishes a complete list, or it is declined for the tick (budget) and the board reports not serving, so every reader keeps its own scan.
	///     An unfinished or declined pass is never shown: a partial board cannot read as "no enemies".
	/// (e) Readers receive the actors the member currently views and apply their old predicates to them, exactly the contract of the walks this replaces (no state of an actor the
	///     member cannot view is reachable: the list holds only actors some member views, and every reader still asks <c>IsVisibleTo(actor, itself)</c> or its old own-visibility test).
	///     Observation RECORDS (frozen facts) instead of live actors are step 5's type (BotFogMemory); this step does not widen what a reader may read.
	/// </summary>
	public sealed class TeamVisibleBoard
	{
		readonly List<OpenRA.Player> members = new();
		readonly Dictionary<OpenRA.Player, int> bits = new();
		readonly HashSet<OpenRA.Player> enemyOwners = new();
		readonly TeamVisibleSetCore<Actor> core = new();
		readonly List<Actor> candidates = new();
		int declinedTick = -1;

		// PERF_LATE_11: valid inside one pass only, both emptied when it ends.
		readonly CloakDetectorList detectors = new();
		readonly Dictionary<OpenRA.Player, ulong> alliedMembers = new();
		bool detectorsListed;

		// TEAM-VISIBLE-PERF-01 (fog first): each enemy candidate's default visibility trait, found once per actor id (an actor's trait set never changes). A null value means
		// no pre-test for that actor (it has none, or more than one): the pass then makes the full engine call alone, exactly as before.
		readonly Dictionary<uint, (Actor Actor, IDefaultVisibility Visibility, Cloak[] Cloaks)> defaultVisibility = new();
		readonly List<uint> defaultVisibilityGone = new();
		readonly bool[] livingMember = new bool[TeamVisibleSetCore<Actor>.MaxMembers];
		int defaultVisibilityPruneTick;
		int fogFirstOn;
		bool fogFirstOff;
#if CAMEO_DEV_LOGGING
		int declinedPasses;
		int lastDeclineLogTick = -250; // not int.MinValue: tick - int.MinValue overflows negative and the first line would never print

		// 2c (b): bytes this board's passes allocated on the calling thread (GC.GetAllocatedBytesForCurrentThread), one summary line per 600 ticks.
		// The engine SimAgg span (SimPass.BotModule / TeamVisibleBoard) has no allocation field, so the pass reports it here instead.
		long allocWindowBytes;
		long allocWindowMaxBytes;
		int allocWindowPasses;
		int allocWindowStartTick;
#endif

		/// <summary>
		/// The most visibility calls one pass may make (enemy-owned actors x living members). About 100-200 ns each for an uncloaked enemy, so a pass stays under 5 ms.
		/// More = the pass is declined for the tick. TEAM-VISIBLE-PERF-01: a cloaked enemy's full call walks every cloak detector in the world, so without the fog pre-test
		/// the real cost per call was about ten times higher (12-12 6v6) and the budget never declined while passes took 5-20 ms.
		/// </summary>
		public const int PassBudgetCalls = 24000;

		/// <summary>TEAM-VISIBLE-PERF-01: how often the default-visibility table drops actors that died or left the world. A memory bound, not a behaviour number.</summary>
		public const int DefaultVisibilityPruneTicks = 1500;

		public int Tick => core.Tick;

		/// <summary>The pass budget rule: enemy-owned actors x living members must not exceed <see cref="PassBudgetCalls"/>. Pure.</summary>
		internal static bool WithinBudget(int candidates, int living) => (long)candidates * living <= PassBudgetCalls;

		/// <summary>True when this tick's pass was completed and published. False = declined for budget: readers must use their own scan this tick.</summary>
		public bool Serves(World world)
		{
			Refresh(world);
			return declinedTick != world.WorldTick;
		}

		public IReadOnlyList<Actor> Items => core.Items;

		/// <summary>Joins the board; returns the member's bit, or -1 when the board is full. Registering again keeps the bit.</summary>
		public int Register(OpenRA.Player player)
		{
			if (bits.TryGetValue(player, out var known))
				return known;

			if (members.Count >= TeamVisibleSetCore<Actor>.MaxMembers)
				return -1;

			var at = 0;
			while (at < members.Count && string.CompareOrdinal(members[at].InternalName, player.InternalName) < 0)
				at++;

			members.Insert(at, player);
			for (var i = 0; i < members.Count; i++)
				bits[members[i]] = i;

			return bits[player];
		}

		public bool IsVisibleTo(uint id, OpenRA.Player member) => bits.TryGetValue(member, out var bit) && core.IsVisibleTo(id, bit);

		/// <summary>
		/// TEAM-VISIBLE-PERF-01: a member's vote for the fog pre-test, given once when it joins. The pre-test is used only while every member asked for it. The kept list and
		/// every bit are the same either way; only the cost differs.
		/// </summary>
		public void VoteFogFirst(bool on)
		{
			if (on)
				fogFirstOn++;
			else
				fogFirstOff = true;
		}

		public bool FogFirst => fogFirstOn > 0 && !fogFirstOff;

		/// <summary>
		/// TEAM-VISIBLE-PERF-01: the engine's default visibility trait of <paramref name="a"/> (the one the Actor keeps for CanBeViewedByPlayer), or null when the pass must not
		/// pre-test: no such trait, or more than one (the lint allows one; the Actor constructor keeps the last). Found once per actor id.
		/// </summary>
		IDefaultVisibility DefaultVisibilityOf(Actor a)
		{
			if (defaultVisibility.TryGetValue(a.ActorID, out var known))
				return known.Visibility;

			IDefaultVisibility found = null;
			var count = 0;
			foreach (var t in a.TraitsImplementing<IDefaultVisibility>())
			{
				found = t;
				count++;
			}

			var visibility = count == 1 ? found : null;
			defaultVisibility[a.ActorID] = (a, visibility, visibility == null ? null : CloaksIfOnlyModifiers(a));
			return visibility;
		}

		/// <summary>
		/// PERF_LATE_11: the cloaks of <paramref name="a"/> when they are all of its visibility modifiers and none can be forced open, so this pass can answer for them; null = the full engine
		/// call decides. Read only after <see cref="DefaultVisibilityOf"/> found a default visibility, which fills the same entry.
		/// </summary>
		Cloak[] OwnCloakTestOf(Actor a) => defaultVisibility.TryGetValue(a.ActorID, out var known) ? known.Cloaks : null;

		static Cloak[] CloaksIfOnlyModifiers(Actor a)
		{
			var cloaks = new List<Cloak>();
			foreach (var m in a.TraitsImplementing<IVisibilityModifier>())
			{
				if (m is not Cloak cloak || cloak.Info.CanBeForcedUncloak)
					return null;

				cloaks.Add(cloak);
			}

			return cloaks.ToArray();
		}

		/// <summary>PERF_LATE_11: the <paramref name="wanted"/> members for whom every cloak of <paramref name="a"/> is open, the engine's Cloak.IsVisible term for term.</summary>
		ulong SeenThroughCloaks(World world, Actor a, Cloak[] cloaks, ulong wanted)
		{
			foreach (var cloak in cloaks)
			{
				if (wanted == 0)
					break;

				if (!cloak.Cloaked)
					continue;

				if (!detectorsListed)
					ListDetectors(world);

				wanted = detectors.SeenBy(a.CenterPosition, cloak.Info.DetectionTypes, AlliedMembers(a.Owner), wanted);
			}

			return wanted;
		}

#if CAMEO_DEV_LOGGING
		static bool AnyCloaked(Cloak[] cloaks)
		{
			foreach (var cloak in cloaks)
				if (cloak.Cloaked)
					return true;

			return false;
		}
#endif

		void ListDetectors(World world)
		{
			detectorsListed = true;
			foreach (var d in world.ActorsWithTrait<DetectCloaked>())
			{
				var inWorld = d.Actor.IsInWorld && d.Actor.OccupiesSpace != null;
				detectors.Add(inWorld, inWorld ? d.Actor.CenterPosition : WPos.Zero, d.Trait.Range.LengthSquared, d.Trait.Info.DetectionTypes, AlliedMembers(d.Actor.Owner));
			}
		}

		/// <summary>The living members <paramref name="owner"/> is allied with, read once per owner and pass.</summary>
		ulong AlliedMembers(OpenRA.Player owner)
		{
			if (alliedMembers.TryGetValue(owner, out var mask))
				return mask;

			for (var i = 0; i < members.Count; i++)
				if (livingMember[i] && owner.IsAlliedWith(members[i]))
					mask |= TeamVisibleSetCore<Actor>.BitOf(i);

			alliedMembers[owner] = mask;
			return mask;
		}

		/// <summary>TEAM-VISIBLE-PERF-01: every <see cref="DefaultVisibilityPruneTicks"/>, drop the entries of actors that died or left the world (one re-read if they come back).</summary>
		void PruneDefaultVisibility(int tick)
		{
			if (tick - defaultVisibilityPruneTick < DefaultVisibilityPruneTicks)
				return;

			defaultVisibilityPruneTick = tick;
			foreach (var entry in defaultVisibility)
				if (entry.Value.Actor.IsDead || !entry.Value.Actor.IsInWorld)
					defaultVisibilityGone.Add(entry.Key);

			foreach (var id in defaultVisibilityGone)
				defaultVisibility.Remove(id);

			defaultVisibilityGone.Clear();
		}

		/// <summary>Completes the pass for the current world tick (once per tick, whoever asks first).</summary>
		public void Refresh(World world)
		{
			var tick = world.WorldTick;
			if (core.Tick == tick || declinedTick == tick)
				return;

			var span = SimAgg.Begin();
#if CAMEO_DEV_LOGGING
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
			var allocStart = System.GC.GetAllocatedBytesForCurrentThread();
#endif
			enemyOwners.Clear();
			foreach (var p in world.Players)
				foreach (var m in members)
					if (m.WinState == WinState.Undefined && m.RelationshipWith(p) == PlayerRelationship.Enemy)
					{
						enemyOwners.Add(p);
						break;
					}

			// The cheap filter first, so the cost of the pass is known before any visibility call is made.
			candidates.Clear();
			foreach (var a in world.Actors)
				if (!a.IsDead && enemyOwners.Contains(a.Owner))
					candidates.Add(a);
#if CAMEO_DEV_LOGGING
			// TEAM-VISIBLE-PERF-01 D0: the walk's share of the pass (world.Actors walk + owner filter), for the RCA split in the next DEV playtest.
			var walkUs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMicroseconds;
			var candidateCount = candidates.Count;
			var fullCalls = 0;
			var fogSkipped = 0;
			var cloakedSeen = 0;
#endif

			var living = 0;
			foreach (var m in members)
				if (m.WinState == WinState.Undefined)
					living++;

			if (!WithinBudget(candidates.Count, living))
			{
				// Declined whole: the previous list is not shown and nothing partial is published.
				declinedTick = tick;
#if CAMEO_DEV_LOGGING
				// S1 (Fable review of S23): a declined pass is a peak-load event, and every reader then runs its own scan. One line per 250 ticks, with the running count, so the playtest shows it.
				declinedPasses++;
				if (tick - lastDeclineLogTick >= 250)
				{
					lastDeclineLogTick = tick;
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
						Log.Write("debug", $"TEAM-VISIBLE declined tick={tick} candidates={candidates.Count} living={living} budget={PassBudgetCalls} declined_total={declinedPasses}");
				}
#endif
				candidates.Clear();
				SimAgg.End(span, SimPass.BotModule, typeof(TeamVisibleBoard));
				return;
			}

			core.Begin();
			var fogFirst = FogFirst;

			// PERF_LATE_11: the engine answers a render-phase question from another snapshot, so the pass's own cloak test is for the simulation only (every bot read is).
			var ownCloakTest = !world.IsRenderTick;
			for (var i = 0; i < members.Count; i++)
				livingMember[i] = members[i].WinState == WinState.Undefined;

			foreach (var a in candidates)
			{
				// TEAM-VISIBLE-PERF-01 (fog first): CanBeViewedByPlayer is (every visibility modifier) AND (the default visibility). Today the only modifier is the engine Cloak, whose
				// sim-path test walks every DetectCloaked actor in the world; the default visibility is a shroud or frozen-state read. Every term is a pure read, so asking the
				// default visibility first and making the full call only when it says visible gives the same bit, and a cloaked enemy under a member's fog no longer walks the
				// detectors for that member. pre == null (switch off, or no single default visibility trait) = the full call alone, as before.
				var pre = fogFirst ? DefaultVisibilityOf(a) : null;
				var cloaks = pre != null && ownCloakTest ? OwnCloakTestOf(a) : null;
				var wanted = 0UL;
				var mask = 0UL;
				for (var i = 0; i < members.Count; i++)
				{
					if (!livingMember[i])
						continue;

					if (pre != null && !pre.IsVisible(a, members[i]))
					{
#if CAMEO_DEV_LOGGING
						fogSkipped++;
#endif
						continue;
					}

					// PERF_LATE_11: the default visibility said yes and only cloaks are left to ask: they are answered once for all members below, from the pass's detector list.
					if (cloaks != null)
					{
						wanted |= TeamVisibleSetCore<Actor>.BitOf(i);
						continue;
					}

#if CAMEO_DEV_LOGGING
					fullCalls++;
#endif
					if (a.CanBeViewedByPlayer(members[i]))
						mask |= TeamVisibleSetCore<Actor>.BitOf(i);
				}

				if (wanted != 0)
				{
#if CAMEO_DEV_LOGGING
					if (AnyCloaked(cloaks))
						cloakedSeen++;
#endif
					mask |= SeenThroughCloaks(world, a, cloaks, wanted);
				}

				core.Add(a.ActorID, a, mask);
			}

			core.End(tick);
#if CAMEO_DEV_LOGGING
			var detectorCount = detectors.Count;
#endif
			detectors.Clear();
			alliedMembers.Clear();
			detectorsListed = false;
			candidates.Clear();
			if (fogFirst)
				PruneDefaultVisibility(tick);

			SimAgg.End(span, SimPass.BotModule, typeof(TeamVisibleBoard));
#if CAMEO_DEV_LOGGING
			// S1 (Fable review): the pass is (all enemy-owned actors) x (living members) visibility calls inside one bot's tick. A pass of 1 ms or more is logged so the cost shows in a 6v6.
			var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			var allocBytes = System.GC.GetAllocatedBytesForCurrentThread() - allocStart;
			allocWindowBytes += allocBytes;
			allocWindowPasses++;
			if (allocBytes > allocWindowMaxBytes)
				allocWindowMaxBytes = allocBytes;

			if (ms >= 1.0)
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"TEAM-VISIBLE pass tick={tick} members={members.Count} kept={core.Items.Count} ms={ms:F2}"
						+ $" candidates={candidateCount} walk_us={walkUs} full_calls={fullCalls} fog_skipped={fogSkipped} fog_first={(fogFirst ? 1 : 0)} alloc_kb={allocBytes / 1024} cloaked={cloakedSeen} detectors={detectorCount}");

			if (tick - allocWindowStartTick >= 600)
			{
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"TEAM-VISIBLE alloc tick={tick} window_ticks={tick - allocWindowStartTick} passes={allocWindowPasses} alloc_kb={allocWindowBytes / 1024} max_pass_kb={allocWindowMaxBytes / 1024}");
				allocWindowStartTick = tick;
				allocWindowBytes = 0;
				allocWindowMaxBytes = 0;
				allocWindowPasses = 0;
			}
#endif
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("BOT-WORLD-MODEL-01 step 4 (layer L1): the team's visible-enemy set. One world scan per team and tick instead of one per bot; the readers (squad manager enemy scan) take the list and their own visibility overlay from it.")]
	public class BotTeamObservationInfo : ConditionalTraitInfo
	{
		[Desc("BOT-WORLD-MODEL-01 step 4 switch (row team_visible_set): off = the bot never joins a board and every reader keeps its own scan.")]
		public readonly bool TeamVisibleSet01 = false;

		[Desc("TEAM-VISIBLE-PERF-01 switch (row team_visible_fog_first): the team pass asks each enemy's default visibility (shroud, fog or frozen state) before the full engine call,",
			"so a cloaked enemy under a member's fog no longer walks every cloak detector for that member. The kept list and every mask bit are the same; only the cost changes.",
			"Used while every member of the board has it on. Off = the full call for every (enemy, member) pair.")]
		public readonly bool TeamVisibleFogFirst = false;

		public override object Create(ActorInitializer init) { return new BotTeamObservation(init.Self, this); }
	}

	public sealed class BotTeamObservation : ConditionalTrait<BotTeamObservationInfo>, IBotTeamObservation, IWorldLoaded
	{
		static readonly Actor[] None = [];

		readonly World world;
		readonly OpenRA.Player player;
		TeamVisibleBoard board;

		public BotTeamObservation(Actor self, BotTeamObservationInfo info)
			: base(info)
		{
			world = self.World;
			player = self.Owner;
		}

		// Armed is also "serving this tick": a pass declined for budget leaves every reader on its own scan (a partial or stale board is never shown).
		public bool Armed => board != null && !IsTraitDisabled && board.Serves(world);

		public int Tick => board?.Tick ?? -1;

		public IReadOnlyList<Actor> VisibleEnemies
		{
			get
			{
				if (!Armed)
					return None;

				board.Refresh(world);
				return board.Items;
			}
		}

#if CAMEO_DEV_LOGGING
		// Read only the published overlay. No Refresh or Serves call on a proof path.
		internal bool PublishedSight(uint id, OpenRA.Player member) => board != null && board.IsVisibleTo(id, member);
#endif

		public bool IsVisibleTo(Actor enemy, OpenRA.Player member)
		{
			if (!Armed || enemy == null)
				return false;

			board.Refresh(world);
			return board.IsVisibleTo(enemy.ActorID, member);
		}

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			// A human player, a bot whose condition leaves the trait disabled at load (the classic bot), or a switch left off never joins a board.
			if (!Info.TeamVisibleSet01 || !player.IsBot || IsTraitDisabled)
				return;

			var candidate = TeamBrain.For(world, player).Board<TeamVisibleBoard>();
			if (candidate.Register(player) >= 0)
			{
				board = candidate;
				board.VoteFogFirst(Info.TeamVisibleFogFirst);
			}
		}
	}
}
