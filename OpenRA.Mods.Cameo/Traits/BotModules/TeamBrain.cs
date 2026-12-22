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
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// TEAM-HIVEMIND-01: the shared memory of one allied team, per world. A module keeps its team-wide state in a board (any class with a
	/// parameterless constructor) and every allied bot reads and writes the same instance through <see cref="Board{T}"/>. The brain itself
	/// holds no game logic and never scans the world: boards are fed by their own modules from what those bots observe, and allies share what
	/// they see, so a board never shows a reader more than its team knows. First board: <see cref="TeamLaneBoard"/> (DEF-LANES-01 P2).
	/// Later boards (claims, targets, build split) plug in the same way with no change here.
	/// </summary>
	public sealed class TeamBrain
	{
		static readonly ConditionalWeakTable<World, Dictionary<string, TeamBrain>> Brains = new();

		readonly Dictionary<Type, object> boards = new();

		public string Key { get; }

		TeamBrain(string key)
		{
			Key = key;
		}

		/// <summary>The key of a team: the lowest member name (ordinal). Every member of the same team gets the same key. Null for no members.</summary>
		public static string TeamKey(IEnumerable<string> memberNames)
		{
			string key = null;
			foreach (var name in memberNames)
				if (name != null && (key == null || string.CompareOrdinal(name, key) < 0))
					key = name;

			return key;
		}

		/// <summary>The team key of a player: itself and its allied combatants. Reads the player list only.</summary>
		public static string TeamKey(World world, OpenRA.Player player)
		{
			return TeamKey(world.Players.Where(p => p == player || (!p.NonCombatant && player.IsAlliedWith(p))).Select(p => p.InternalName));
		}

		public static TeamBrain For(World world, OpenRA.Player player)
		{
			return For(world, TeamKey(world, player));
		}

		public static TeamBrain For(World world, string teamKey)
		{
			var brains = Brains.GetValue(world, _ => new Dictionary<string, TeamBrain>(StringComparer.Ordinal));
			if (!brains.TryGetValue(teamKey, out var brain))
				brains[teamKey] = brain = new TeamBrain(teamKey);

			return brain;
		}

		/// <summary>The team's board of type <typeparamref name="T"/>, created on first use and shared by every member.</summary>
		public T Board<T>() where T : class, new()
		{
			if (boards.TryGetValue(typeof(T), out var existing))
				return (T)existing;

			var board = new T();
			boards[typeof(T)] = board;
			return board;
		}
	}

	/// <summary>
	/// DEF-LANES-01 P2 / TEAM-HIVEMIND-01: the lane threat of a whole team. Each member bot lists its own lane memory (fed only by its own damage
	/// events) with its home cell; allies read the list to find where the team is attacked most and hardest. World-free (tested). Members are kept
	/// in the ordinal order of their keys, never in join or enumeration order, so every read folds the team the same way.
	/// </summary>
	public sealed class TeamLaneBoard
	{
		public sealed class Member
		{
			public string Key;
			public DefenseLanes Lanes;
			public int HomeX, HomeY;
			public int DecayPermille, DecayIntervalTicks;

			/// <summary>True once the member is out of the game (defeated). Null = never. The board drops such a member on its next decay.</summary>
			public Func<bool> Gone;

			/// <summary>M3-b S3c: drains this member's own danger feed up to now (null = the member reads no feed). Called before the board reads its lanes.</summary>
			public Action Sync;
			public Func<int, CPos?> LocalEntry;
			public Action<int> MirrorPlacement;
		}

		readonly List<Member> members = new();

		public IReadOnlyList<Member> Members => members;

		/// <summary>Lists a member's lane memory; a member that joins again replaces its earlier entry in place.</summary>
		public Member Join(string key, DefenseLanes lanes, int homeX, int homeY, int decayPermille, int decayIntervalTicks, Func<bool> gone = null)
		{
			var member = new Member
			{
				Key = key, Lanes = lanes, HomeX = homeX, HomeY = homeY, DecayPermille = decayPermille, DecayIntervalTicks = decayIntervalTicks, Gone = gone
			};

			for (var i = 0; i < members.Count; i++)
				if (string.Equals(members[i].Key, key, StringComparison.Ordinal))
				{
					members[i] = member;
					return member;
				}

			var at = 0;
			while (at < members.Count && string.CompareOrdinal(members[at].Key, key) < 0)
				at++;

			members.Insert(at, member);
			return member;
		}

		public void Leave(string key)
		{
			members.RemoveAll(m => string.Equals(m.Key, key, StringComparison.Ordinal));
		}

		/// <summary>M3-b S3c: drains each admitted member's own danger feed up to now, so the board reads every member's lanes as of this tick.</summary>
		public void SyncMembers(Func<string, bool> admitted = null)
		{
			foreach (var m in members)
				if ((admitted == null || admitted(m.Key)) && m.Sync != null)
					m.Sync();
		}

		/// <summary>Drops the members that are out of the game, then applies each remaining member's own decay up to <paramref name="tick"/>.</summary>
		public void Decay(int tick, Func<string, bool> admitted = null)
		{
			members.RemoveAll(m => (admitted == null || admitted(m.Key)) && m.Gone != null && m.Gone());
			foreach (var m in members)
				if (admitted == null || admitted(m.Key))
					m.Lanes.Decay(tick, m.DecayPermille, m.DecayIntervalTicks);
		}

		/// <summary>
		/// The heaviest lane of any member but <paramref name="selfKey"/> (the lowest key, then the lowest lane, on a tie), by its effective weight:
		/// the defences the team already placed on a lane lower it (<see cref="DefenseLanes.EffectiveWeight"/>), so allies spread over the team's
		/// lanes instead of piling onto one. False when no ally lane holds weight.
		/// </summary>
		public bool HeaviestAlly(string selfKey, int spreadPermille, out Member member, out int lane, out int weight, Func<string, bool> admitted = null)
		{
			member = null;
			lane = -1;
			weight = 0;
			foreach (var m in members)
			{
				if (string.Equals(m.Key, selfKey, StringComparison.Ordinal) || (admitted != null && !admitted(m.Key)))
					continue;

				for (var b = 0; b < m.Lanes.Buckets; b++)
				{
					var w = m.Lanes.EffectiveWeight(b, spreadPermille);
					if (w > weight)
					{
						weight = w;
						lane = b;
						member = m;
					}
				}
			}

			return member != null;
		}

		/// <summary>The largest summed lane weight of any member but <paramref name="selfKey"/>: the hardest-hit ally.</summary>
		public int MaxAllyTotal(string selfKey, Func<string, bool> admitted = null)
		{
			var max = 0;
			foreach (var m in members)
				if (!string.Equals(m.Key, selfKey, StringComparison.Ordinal) && (admitted == null || admitted(m.Key)))
					max = Math.Max(max, m.Lanes.Total());

			return max;
		}
	}

	/// <summary>
	/// M3-d D1/D2: the paged field step of the team threat board, world-free (tested). Each region gets the three steps the per-bot influence
	/// layer applies (<see cref="BotInfluenceLayers"/>, shared helpers): the EMA toward its remembered value, the staleness blend, and the
	/// one-hop spread over its neighbours. A cycle is two phases over the regions (blend, then spread), run in pages. The input is copied when
	/// the cycle starts, so the cycle reads a frozen snapshot whatever the caller does with its arrays afterwards. The published values swap in
	/// only when the whole cycle has run, so readers always see the last complete cycle and never a partial one.
	/// </summary>
	public sealed class ThreatFieldCore
	{
		public sealed class Input
		{
			public int[] Ground, Air, Staleness;
			public Func<int, IReadOnlyList<int>> Neighbours;
			public int AlphaPercent, DecayTicks, SpreadPercent;
		}

		readonly int count;
		readonly int[] inGround, inAir, inStaleness;   // the open cycle's frozen input
		float[] histGround, histAir;                   // the EMA history as of the last complete cycle
		float[] nextGround, nextAir;                   // the history the open cycle publishes; swapped in at completion
		int[] blendGround, blendAir;                   // phase one: each region's staleness-blended threat
		int[] pendGround, pendAir;                     // phase two: each region's spread value, being written
		int[] pubGround, pubAir;                       // published: the last complete cycle's spread values
		Func<int, IReadOnlyList<int>> neighbours;
		float alpha;
		int decayTicks, spreadPercent;
		int cursor;
		bool open;

		public ThreatFieldCore(int regionCount)
		{
			count = Math.Max(0, regionCount);
			inGround = new int[count];
			inAir = new int[count];
			inStaleness = new int[count];
			histGround = new float[count];
			histAir = new float[count];
			nextGround = new float[count];
			nextAir = new float[count];
			blendGround = new int[count];
			blendAir = new int[count];
			pendGround = new int[count];
			pendAir = new int[count];
			pubGround = new int[count];
			pubAir = new int[count];
		}

		public int Count => count;

		public bool Open => open;

		/// <summary>
		/// Starts a cycle. The arrays (one entry per region) are copied now, so later changes by the caller do not reach the cycle. The neighbour
		/// function must give the same answer for as long as the cycle is open (region topology is fixed per region generation).
		/// A partial cycle is dropped; the published values are untouched.
		/// </summary>
		public void Start(Input source)
		{
			if (source.Ground.Length != count || source.Air.Length != count || source.Staleness.Length != count)
				throw new ArgumentException("every threat and staleness array must hold one entry per region", nameof(source));

			Array.Copy(source.Ground, inGround, count);
			Array.Copy(source.Air, inAir, count);
			Array.Copy(source.Staleness, inStaleness, count);
			neighbours = source.Neighbours;
			alpha = Math.Clamp(source.AlphaPercent, 0, 100) / 100f;
			decayTicks = source.DecayTicks;
			spreadPercent = Math.Clamp(source.SpreadPercent, 0, 100);
			cursor = 0;
			open = true;
		}

		/// <summary>Runs up to <paramref name="pageSize"/> steps of the open cycle. True when the cycle completed and its values are published.</summary>
		public bool Step(int pageSize)
		{
			if (!open)
				return false;

			var total = 2 * count;
			var stop = Math.Min(total, cursor + Math.Max(1, pageSize));
			for (; cursor < stop; cursor++)
				if (cursor < count)
					Blend(cursor);
				else
					Spread(cursor - count);

			if (cursor < total)
				return false;

			(pubGround, pendGround) = (pendGround, pubGround);
			(pubAir, pendAir) = (pendAir, pubAir);
			(histGround, nextGround) = (nextGround, histGround);
			(histAir, nextAir) = (nextAir, histAir);
			neighbours = null;
			open = false;
			return true;
		}

		/// <summary>The published threat of one region in one domain: zero outside the field or before the first complete cycle.</summary>
		public int ThreatAt(int index, bool airborne)
		{
			if (index < 0 || index >= count)
				return 0;

			return airborne ? pubAir[index] : pubGround[index];
		}

		void Blend(int i)
		{
			nextGround[i] = BotInfluenceLayers.EmaToward(inGround[i], histGround[i], alpha);
			nextAir[i] = BotInfluenceLayers.EmaToward(inAir[i], histAir[i], alpha);
			blendGround[i] = BotInfluenceLayers.BlendWithHistory(inGround[i], nextGround[i], inStaleness[i], decayTicks);
			blendAir[i] = BotInfluenceLayers.BlendWithHistory(inAir[i], nextAir[i], inStaleness[i], decayTicks);
		}

		void Spread(int i)
		{
			// SpreadOne returns the own value unchanged at spreadPercent 0.
			var (g, a) = BotInfluenceLayers.SpreadOne(blendGround, blendAir, i, neighbours(i), count, spreadPercent);
			pendGround[i] = g;
			pendAir[i] = a;
		}
	}

	/// <summary>
	/// M3-d D1/D2: the team's threat board by region index and domain. The writer is the team memory's writer (the caller passes it in: the lowest
	/// living index, TeamMemoryCore.WriterOf). Only the writer works, one page of the cycle per call, and a cycle publishes the generation it started with.
	/// The input is built only when a cycle starts (the source is called once per cycle), so the copy is paid once.
	/// Progress: an open cycle keeps running while its writer is unchanged, even if the generation moves on, so a generation that changes every tick
	/// still publishes. The next cycle starts only after the open one completes, and only for a generation not yet published.
	/// Hand-over: a new writer restarts the open cycle from its own snapshot of the current generation.
	/// The region count comes from the input; a change of count drops the field (the index space changed).
	/// </summary>
	public class TeamThreatBoard
	{
		ThreatFieldCore core;
		int published = int.MinValue;
		int cycleGeneration = int.MinValue;
		int cycleWriter = -1;

		public TeamThreatBoard()
		{
		}

		public TeamThreatBoard(int regionCount)
		{
			core = new ThreatFieldCore(regionCount);
		}

		/// <summary>
		/// The START generation of the last complete cycle (the memory generation the published field was built from); int.MinValue before the
		/// first complete cycle. With a memory generation that moves every tick it lags by at least one cycle, so a reader must not compare it for
		/// equality with the memory generation: the gate is "a cycle has published" (M3-d D2 step 1, N1).
		/// </summary>
		public int Generation => published;

		public int ThreatAt(int index, bool airborne)
		{
			return core == null ? 0 : core.ThreatAt(index, airborne);
		}

		public bool Publish(int selfAt, int writerAt, int generation, ThreatFieldCore.Input input, int pageSize)
		{
			return Publish(selfAt, writerAt, generation, () => input, pageSize);
		}

		public bool Publish(int selfAt, int writerAt, int generation, Func<ThreatFieldCore.Input> source, int pageSize)
		{
			if (writerAt < 0 || selfAt != writerAt)
				return false;

			if (core == null || !core.Open || cycleWriter != writerAt)
			{
				if (generation == published)
					return false;

				var input = source();
				if (core == null || core.Count != input.Ground.Length)
				{
					core = new ThreatFieldCore(input.Ground.Length);
					published = int.MinValue;
				}

				core.Start(input);
				cycleGeneration = generation;
				cycleWriter = writerAt;
			}

			if (!core.Step(pageSize))
				return false;

			published = cycleGeneration;
			return true;
		}
	}

	/// <summary>M3-d D2: the army-only board (ground = ArmyValue only). Its own cycle and field; the same rules as TeamThreatBoard.</summary>
	public sealed class TeamThreatArmyBoard : TeamThreatBoard
	{
	}

	/// <summary>
	/// M3-d D2: the threat feed from the rolled-up team records of the covered enemies. Per region, the same sums the per-bot influence layer
	/// takes (ArmyValue + DefenceValue on ground, AntiAirValue on air; the army-only feed takes ArmyValue on ground), and the same staleness
	/// (the stalest table's age; a region a table does not have is never-seen; no table at all is never-seen).
	/// </summary>
	public static class ThreatFeed
	{
		/// <summary>True when the team board covers every enemy the bot's own tables know. Otherwise the board is not a view of all of them, and the readers keep the per-bot path.</summary>
		public static bool CoversEveryEnemy<T>(IEnumerable<T> covered, IEnumerable<T> known)
		{
			var set = new HashSet<T>(covered);
			foreach (var enemy in known)
				if (!set.Contains(enemy))
					return false;

			return true;
		}

		public static void Fill(int count, IReadOnlyList<RegionMemory.Region[]> tables, bool armyOnly, int tick, int staleAfterTicks,
			int[] ground, int[] air, int[] staleness)
		{
			var neverSeen = tick + Math.Max(0, staleAfterTicks);
			for (var i = 0; i < count; i++)
			{
				var stalest = tables.Count == 0 ? neverSeen : 0;
				var g = 0;
				var a = 0;
				foreach (var table in tables)
				{
					var region = table != null && i < table.Length ? table[i] : null;
					if (region == null)
					{
						stalest = Math.Max(stalest, neverSeen);
						continue;
					}

					g += armyOnly ? region.ArmyValue : region.ArmyValue + region.DefenceValue;
					a += armyOnly ? 0 : region.AntiAirValue;
					stalest = Math.Max(stalest, region.EverSeen ? tick - region.LastSeenTick : neverSeen);
				}

				ground[i] = g;
				air[i] = a;
				staleness[i] = stalest;
			}
		}
	}
}
