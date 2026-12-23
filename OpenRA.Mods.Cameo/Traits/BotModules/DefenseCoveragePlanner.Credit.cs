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
using System.Text.Json;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// One ledger per player. Scalar cells keep the save independent of CPos serialization.
	public sealed record DefenseReceipt(string Item, int X, int Y, int SiteX, int SiteY,
		int EntryX, int EntryY, int Tick, string Member, int Lane);

	public sealed class DefenseReceipts
	{
		public const int Capacity = 16;
		public const int Lifetime = 750;
		readonly List<DefenseReceipt> pending = new();
		public int Dropped { get; private set; }

		void Expire(int tick) => pending.RemoveAll(r => r.Tick > tick || (long)tick - r.Tick >= Lifetime);

		public void Order(DefenseReceipt receipt)
		{
			Expire(receipt.Tick);
			pending.RemoveAll(r => r.X == receipt.X && r.Y == receipt.Y);
			if (pending.Count == Capacity)
			{
				pending.RemoveAt(0);
				Dropped++;
			}

			pending.Add(receipt);
		}

		public DefenseReceipt Take(string item, CPos cell, int tick)
		{
			Expire(tick);
			var index = pending.FindIndex(r => r.X == cell.X && r.Y == cell.Y);
			if (index < 0)
				return null;

			var receipt = pending[index];
			pending.RemoveAt(index);
			return item == receipt.Item ? receipt : null;
		}

		public DefenseReceipt[] Snapshot(int tick)
		{
			Expire(tick);
			return pending.ToArray();
		}
	}

	public partial class DefenseCoveragePlanner
	{
		const string LocalSaveKey = "DefenseSitesV1";
		sealed record Observation(int X, int Y, int SourceX, int SourceY, int Tick);
		sealed record LocalState(DefenseReceipt[] Orders, Observation[] Hits);
		readonly DefenseReceipts receipts = new();
		DefenseReceipt proposal;

		// Queried only for the already admitted winning ally. Reuse that player's
		// footprint boundary rather than inventing an entry on the search radius.
		CPos? TeamEntry(int lane)
		{
			if (!LocalSites || lanes == null || lane < 0 || lane >= lanes.Buckets)
				return null;

			baseBuilders ??= player.PlayerActor.TraitsImplementing<BaseBuilderBotModuleCA>().ToArray();
			var builder = baseBuilders.FirstOrDefault(b => b.IsTraitEnabled());
			if (builder == null)
				return null;

			var home = player.HomeLocation;
			var (x, y) = DefenseLanes.Direction(lane, lanes.Buckets, WideRadius);
			return Boundary(home, YardCells(builder))[DefenseLanes.Bucket(x, y, EdgeSectors)];
		}

		// The proposal is synchronous scratch only. Only an emitted matching order survives the visit.
		void Propose(ActorInfo defense, CPos cell, CPos site, Entry[] entries, int lane, TeamLaneBoard.Member ally)
		{
			proposal = null;
			var owner = ally?.Key ?? player.InternalName;
			var home = ally == null ? player.HomeLocation : new CPos(ally.HomeX, ally.HomeY);
			var memory = ally?.Lanes ?? lanes;
			if (memory == null || entries == null || cell.Layer != 0 || site.Layer != 0)
				return;

			foreach (var entry in entries)
			{
				var bearing = entry.Cell - home;
				var bucket = DefenseLanes.Bucket(bearing.X, bearing.Y, memory.Buckets);
				if (entry.Weight <= 0 || !Reaches(defense, cell, entry.Cell) || (lane >= 0 && lane != bucket))
					continue;

				proposal = new DefenseReceipt(defense.Name, cell.X, cell.Y, site.X, site.Y, entry.Cell.X, entry.Cell.Y,
					world.WorldTick, owner, lane);
				break;
			}
		}

		static bool Reaches(ActorInfo defense, CPos cell, CPos entry)
		{
			var distance = (long)(entry - cell).LengthSquared * 1024 * 1024;
			foreach (var arm in defense.TraitInfos<ArmamentInfo>())
			{
				var weapon = arm.WeaponInfo;
				if (weapon != null && distance <= (long)weapon.Range.Length * weapon.Range.Length
					&& distance >= (long)weapon.MinRange.Length * weapon.MinRange.Length)
					return true;
			}

			return false;
		}

		void IBotSiteDefenseAdvisor.OrderedDefense(string item, CPos cell, bool selected)
		{
			var receipt = proposal;
			proposal = null;
			receipts.Take(item, cell, world.WorldTick);
			if (selected && receipt != null && receipt.Tick == world.WorldTick && receipt.Item == item
				&& receipt.X == cell.X && receipt.Y == cell.Y)
			{
				receipts.Order(receipt);
#if CAMEO_DEV_LOGGING
				if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
					Log.Write("debug", $"DEF-LOCAL pending bot={player.InternalName} member={receipt.Member} lane={receipt.Lane} item={item} " +
						$"cell={cell} dropped={receipts.Dropped} tick={receipt.Tick}");
#endif
			}
#if CAMEO_DEV_LOGGING
			else if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"DEF-LOCAL no_credit {item} {cell} reason=fallback_or_no_intercept tick={world.WorldTick}");
#endif
		}

		void ConfirmDefense(Actor actor)
		{
			var receipt = receipts.Take(actor.Info.Name, actor.Location, world.WorldTick);
			if (receipt == null || actor.Generation != 0 || actor.IsDead || !LocalSites)
				return;

			var entry = new CPos(receipt.EntryX, receipt.EntryY);
			var site = new CPos(receipt.SiteX, receipt.SiteY);
			if (!world.Map.Contains(entry) || !world.Map.Contains(site) || (entry - site).LengthSquared > WideRadius * WideRadius
				|| !Reaches(actor.Info, actor.Location, entry))
				return;

			if (receipt.Lane >= 0)
			{
				if (!LaneMemberAdmitted(receipt.Member))
					return;

				var member = laneBoard?.Members.FirstOrDefault(m => m.Key == receipt.Member);
				if (member == null || member.Gone?.Invoke() == true || receipt.Lane >= member.Lanes.Buckets
					|| member.Lanes.Weight(receipt.Lane) <= 0)
					return;

				member.Lanes.NotePlaced(receipt.Lane);
				member.MirrorPlacement?.Invoke(receipt.Lane);
			}

			laneSplit.NotePlacement(receipt.Lane >= 0);
#if CAMEO_DEV_LOGGING
			if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(world))
				Log.Write("debug", $"DEF-LOCAL confirmed bot={player.InternalName} member={receipt.Member} lane={receipt.Lane} item={receipt.Item} " +
					$"cell={actor.Location} site={site} entry={entry} ordered_tick={receipt.Tick} lag_ticks={world.WorldTick - receipt.Tick} tick={world.WorldTick}");
#endif
		}

		string SaveLocal() => SaveLocal(receipts, sightings, world.WorldTick);

		public static string SaveLocal(DefenseReceipts pending, IEnumerable<(CPos Victim, CPos Source, int Tick)> sightings, int tick)
		{
			var hits = sightings.Select(h => new Observation(h.Victim.X, h.Victim.Y, h.Source.X, h.Source.Y, h.Tick)).ToArray();
			return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new LocalState(pending.Snapshot(tick), hits)));
		}

		void RestoreLocal(string text) => RestoreLocal(text, receipts, ObserveLocal);

		public static void RestoreLocal(string text, DefenseReceipts pending, Action<CPos, CPos, int> observe)
		{
			if (string.IsNullOrEmpty(text) || text.Length > 65536)
				return;

			LocalState state;
			try
			{
				state = JsonSerializer.Deserialize<LocalState>(Convert.FromBase64String(text));
			}
			catch (Exception ex) when (ex is FormatException || ex is JsonException)
			{
				return;
			}

			if (state?.Orders == null || state.Hits == null || state.Orders.Length > DefenseReceipts.Capacity || state.Hits.Length > 32)
				return;

			foreach (var order in state.Orders)
				if (order != null && order.Tick >= 0 && order.Lane >= -1 && order.Item != null && order.Member != null)
					pending.Order(order);

			foreach (var hit in state.Hits)
				if (hit != null && hit.Tick >= 0)
					observe(new CPos(hit.X, hit.Y), new CPos(hit.SourceX, hit.SourceY), hit.Tick);
		}
	}
}
