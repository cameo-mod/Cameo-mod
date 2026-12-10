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
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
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
#if CAMEO_DEV_LOGGING
		int declinedPasses;
		int lastDeclineLogTick = -250; // not int.MinValue: tick - int.MinValue overflows negative and the first line would never print
#endif

		/// <summary>The most visibility calls one pass may make (enemy-owned actors x living members). About 100-200 ns each, so a pass stays under 5 ms. More = the pass is declined for the tick.</summary>
		public const int PassBudgetCalls = 24000;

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

		/// <summary>Completes the pass for the current world tick (once per tick, whoever asks first).</summary>
		public void Refresh(World world)
		{
			var tick = world.WorldTick;
			if (core.Tick == tick || declinedTick == tick)
				return;

			var span = SimAgg.Begin();
#if CAMEO_DEV_LOGGING
			var started = System.Diagnostics.Stopwatch.GetTimestamp();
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
					Log.Write("debug", $"TEAM-VISIBLE declined tick={tick} candidates={candidates.Count} living={living} budget={PassBudgetCalls} declined_total={declinedPasses}");
				}
#endif
				candidates.Clear();
				SimAgg.End(span, SimPass.BotModule, typeof(TeamVisibleBoard));
				return;
			}

			core.Begin();
			foreach (var a in candidates)
			{
				var mask = 0UL;
				for (var i = 0; i < members.Count; i++)
					if (members[i].WinState == WinState.Undefined && a.CanBeViewedByPlayer(members[i]))
						mask |= TeamVisibleSetCore<Actor>.BitOf(i);

				core.Add(a.ActorID, a, mask);
			}

			core.End(tick);
			candidates.Clear();
			SimAgg.End(span, SimPass.BotModule, typeof(TeamVisibleBoard));
#if CAMEO_DEV_LOGGING
			// S1 (Fable review): the pass is (all enemy-owned actors) x (living members) visibility calls inside one bot's tick. A pass of 1 ms or more is logged so the cost shows in a 6v6.
			var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
			if (ms >= 1.0)
				Log.Write("debug", $"TEAM-VISIBLE pass tick={tick} members={members.Count} kept={core.Items.Count} ms={ms:F2}");
#endif
		}
	}

	[TraitLocation(SystemActors.Player)]
	[Desc("BOT-WORLD-MODEL-01 step 4 (layer L1): the team's visible-enemy set. One world scan per team and tick instead of one per bot; the readers (squad manager enemy scan) take the list and their own visibility overlay from it.")]
	public class BotTeamObservationInfo : ConditionalTraitInfo
	{
		[Desc("BOT-WORLD-MODEL-01 step 4 switch (row team_visible_set): off = the bot never joins a board and every reader keeps its own scan.")]
		public readonly bool TeamVisibleSet01 = false;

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
				board = candidate;
		}
	}
}
