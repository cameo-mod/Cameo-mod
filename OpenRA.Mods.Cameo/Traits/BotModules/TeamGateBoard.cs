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
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// DEF-LANES P3b: the gates a team defends, on the team brain. One zone graph and one obligations store per team (the topology has one
	/// locomotor), and per defended base zone the applicability pass. Holds state only; the members' planners do the work under the world's
	/// lane budget. Not saved: after a load it is rebuilt from the topology and the standing defences, like the other team boards.
	/// </summary>
	public sealed class TeamGateBoard
	{
		public sealed class Member
		{
			public string Key;
			public CPos Home;
			public Func<bool> Gone;

			/// <summary>The member's base zone in the board's graph, -1 = none. Valid for <see cref="TeamGateBoard.Graph"/> only.</summary>
			public int BaseZone = -1;
		}

		static readonly ConditionalWeakTable<World, LaneWorkBudget> Budgets = new();

		/// <summary>The one lane budget of a world, shared by every seat of every team (note 04 C).</summary>
		public static LaneWorkBudget BudgetOf(World world, int perTick, int minPerSeat) =>
			Budgets.GetValue(world, _ => new LaneWorkBudget(perTick, minPerSeat));

		readonly SortedDictionary<string, Member> members = new(StringComparer.Ordinal);
		readonly List<string> memberKeys = [];
		readonly Dictionary<int, LaneReach> reachByZone = [];
		int[] sources = [];

		public readonly LaneObligations Store = new();
		public LaneGraph Graph { get; private set; }

		/// <summary>Bumped when the members or their homes changed: the obligations must be laid out again.</summary>
		public int MembersVersion { get; private set; }

		/// <summary>The members version and graph the store was last laid out for.</summary>
		public int LaidOutMembers = -1;
		public int LaidOutGeneration = int.MinValue;

		/// <summary>The store generation whose standing defences (of every member and ally) were queued as cover jobs, by the first member that read it.</summary>
		public int QueuedGeneration = -1;

		/// <summary>The enemy source zones the reach passes were started with, as text (ascending ids), null = none seen yet.</summary>
		public string SourcesKey { get; private set; }

		public IReadOnlyList<string> MemberKeys => memberKeys;
		public IEnumerable<Member> Members => members.Values;

		public Member Join(string key, CPos home, Func<bool> gone)
		{
			if (members.TryGetValue(key, out var member) && member.Home == home)
			{
				member.Gone = gone;
				return member;
			}

			members[key] = member = new Member { Key = key, Home = home, Gone = gone };
			RefreshKeys();
			return member;
		}

		public void Leave(string key)
		{
			if (members.Remove(key))
				RefreshKeys();
		}

		void RefreshKeys()
		{
			memberKeys.Clear();
			memberKeys.AddRange(members.Keys);
			MembersVersion++;
		}

		public bool IsMember(string key) => members.ContainsKey(key);

		public bool IsGone(string key) => !members.TryGetValue(key, out var member) || (member.Gone != null && member.Gone());

		/// <summary>A newer topology generation replaces the graph; an older or equal one is ignored. True = replaced.</summary>
		public bool Adopt(LaneGraph graph)
		{
			if (Graph != null && graph.Generation <= Graph.Generation)
				return false;

			Graph = graph;
			reachByZone.Clear();
			return true;
		}

		/// <summary>Starts the reach passes again for a changed set of enemy source zones (ascending). Null or empty = none seen yet.</summary>
		public void SetSources(IReadOnlyList<int> sourceZones)
		{
			var key = sourceZones == null || sourceZones.Count == 0 ? null : string.Join(",", sourceZones);
			if (string.Equals(key, SourcesKey, StringComparison.Ordinal))
				return;

			SourcesKey = key;
			sources = sourceZones == null ? [] : [.. sourceZones];
			reachByZone.Clear();

			// Until the new passes are done every gate counts as applicable again (the safe side): a stale "not applicable" must not outlive its sources.
			// No source seen yet also means applicable (intended: the map's spawn points are not available here, so nothing is ruled out before a sighting).
			for (var i = 0; i < Store.Count; i++)
				Store.SetApplicable(i, true);
		}

		/// <summary>The applicability pass of one defended base zone, created on first use. Null while no source was seen (= applicable).</summary>
		public LaneReach ReachFor(int baseZone)
		{
			if (Graph == null || sources.Length == 0 || baseZone < 0)
				return null;

			if (!reachByZone.TryGetValue(baseZone, out var reach))
				reachByZone[baseZone] = reach = new LaneReach(Graph, [baseZone], sources);

			return reach;
		}

		/// <summary>The first reach pass that is not done, in ascending zone order of the members' base zones; null = none.</summary>
		public LaneReach PendingReach()
		{
			foreach (var member in members.Values)
			{
				var reach = ReachFor(member.BaseZone);
				if (reach != null && !reach.Done)
					return reach;
			}

			return null;
		}
	}
}
