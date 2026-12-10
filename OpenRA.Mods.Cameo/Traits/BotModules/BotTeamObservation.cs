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
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// BOT-WORLD-MODEL-01 step 4: one visible-enemy scan per team. The members are the registered bots of one TeamBrain team, in ordinal order of their internal
	/// names (the bit of a member is its place in that order, fixed once every bot has loaded). A pass walks the world once, in actor-id order, and keeps the
	/// enemies at least one living member can view, each with the mask of the members that can. The pass is idempotent per world tick: whichever member reads first
	/// in a tick runs it, so the result never depends on which bot's modules tick first. Unsynced like every bot module (read and written only from bot ticks).
	/// </summary>
	public sealed class TeamVisibleBoard
	{
		readonly List<OpenRA.Player> members = new();
		readonly Dictionary<OpenRA.Player, int> bits = new();
		readonly HashSet<OpenRA.Player> enemyOwners = new();
		readonly TeamVisibleSetCore<Actor> core = new();

		public int Tick => core.Tick;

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
			if (core.Tick == tick)
				return;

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

			core.Begin();
			foreach (var a in world.Actors)
			{
				if (a.IsDead || !enemyOwners.Contains(a.Owner))
					continue;

				var mask = 0UL;
				for (var i = 0; i < members.Count; i++)
					if (members[i].WinState == WinState.Undefined && a.CanBeViewedByPlayer(members[i]))
						mask |= TeamVisibleSetCore<Actor>.BitOf(i);

				core.Add(a.ActorID, a, mask);
			}

			core.End(tick);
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

		public bool Armed => board != null && !IsTraitDisabled;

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
