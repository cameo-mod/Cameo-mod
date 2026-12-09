#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System;
using System.Collections.Generic;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// PRESSURE-C4 P4: the order_src row (DEV builds only, log only; nothing reads it). Written when a squad or play scope (BotOrderSource) is open at queue time,
	// deduped per (source, detail type, code, tier, order string, exact target cell) and 300 ticks. Fixed schema (Workhorse F1e E3 reads it): seat, topic order_src, reason = source text,
	// issuer, order, members, x, y (-1 = no target), cell ("x,y" or "-"), tier. A change needs a successor doc.
	public sealed partial class ModularBot
	{
		const int OrderSrcPeriodTicks = 300;
		readonly Dictionary<(string Source, object Detail, int Code, int Tier, string Order, int Block), int> orderSrcLast = new();

		void NoteOrderSource(Order order, string by)
		{
			if (!BotOrderSource.TryKey(out var source, out var detailKey, out var code, out var tier))
				return;

			var now = world.WorldTick;
			var hasCell = order.Target.Type != TargetType.Invalid;
			var cell = hasCell ? world.Map.CellContaining(order.Target.CenterPosition) : default;
			// The exact target cell is part of the key (agreed with Workhorse for the E3 reader): a second order of the same squad to another cell within the window is its own row.
			var key = (source, detailKey, code, tier, order.OrderString, hasCell ? cell.X * 65536 + cell.Y : -1);
			if (orderSrcLast.TryGetValue(key, out var last) && now - last < OrderSrcPeriodTicks)
				return;

			orderSrcLast[key] = now;
			var codeName = source == "squad" ? ((SquadCAType)code).ToString() : null;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, by ?? "none")
				.Int("seat", moduleLogSeat)
				.Str("topic", "order_src")
				.Str("reason", BotOrderSource.Describe(source, detailKey, code, codeName))
				.Str("issuer", by ?? "none")
				.Str("order", order.OrderString)
				.Int("members", order.GroupedActors?.Length ?? 1)
				.Int("x", hasCell ? cell.X : -1)
				.Int("y", hasCell ? cell.Y : -1)
				.Str("cell", hasCell ? cell.X + "," + cell.Y : "-")
				.Str("tier", tier >= 0 ? ((TargetTier)tier).ToString() : string.Empty));
		}
	}
}
#endif
