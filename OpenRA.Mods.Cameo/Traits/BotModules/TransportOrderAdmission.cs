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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal static class TransportOrderAdmission
	{
		internal static string OrderIssuer(string issuer, string order, bool grouped)
		{
			if (order == "EnterTransport")
				return HasIssuer("LoadCargoBotModuleAS", issuer) ? "LoadCargoBotModuleAS" : null;

			if (order == "EnterGarrison" || (grouped && order == "AttackMove"))
			{
				if (HasIssuer("GarrisonContestBotModule", issuer))
					return "GarrisonContestBotModule";

				if (HasIssuer("LoadGarrisonerBotModuleCA", issuer))
					return "LoadGarrisonerBotModuleCA";
			}

			return null;
		}

		static bool HasIssuer(string type, string issuer) =>
			issuer == type || (issuer != null && issuer.Length > type.Length && issuer[type.Length] == '@' &&
				issuer.StartsWith(type, StringComparison.Ordinal));

		internal static BotLeaseStamp? CapturedStamp<TKey>(BotOrderStamps<TKey> stamps, TKey unit) =>
			stamps != null && stamps.TryGet(unit, out var stamp) ? stamp : null;

		internal static bool SquadShadowLane(string issuer, bool emergency) =>
			!emergency && HasIssuer("SquadManagerBotModuleCA", issuer);

		internal static bool Refuses(string issuerType, BotLease? lease, BotLeaseStamp? stamp) =>
			issuerType != null && !(lease is BotLease held && held.Token != 0 && HasIssuer(issuerType, held.Owner) &&
				stamp == BotOrderStale.Stamp(held));

		// A newer mission owned by the same module may already have its own orders.
		// Preserve it. An absent or foreign lease is left alone while the old membership is removed.
		internal static TransportRecovery Recovery(string issuerType, BotLease? lease, BotLeaseStamp? stamp)
		{
			if (lease is BotLease held && HasIssuer(issuerType, held.Owner))
				return Refuses(issuerType, held, stamp) ? TransportRecovery.Ignore : TransportRecovery.ReleaseAndRemove;

			return TransportRecovery.Remove;
		}

		internal static bool AlreadyWalking<TKey>(HashSet<TKey> active, TKey unit) => active != null && active.Contains(unit);
	}

	internal enum TransportRecovery { Ignore, Remove, ReleaseAndRemove }

	internal readonly record struct TransportEviction<TKey>(TKey Unit, string Issuer, string IssuerType, BotLeaseStamp? Stamp);

	internal sealed class TransportEvictions<TKey>
	{
		readonly Queue<(TKey Unit, string Issuer)> order = new();
		readonly Dictionary<(TKey Unit, string Issuer), TransportEviction<TKey>> pending = new();

		internal int Count => pending.Count;

		internal void Add(TransportEviction<TKey> member)
		{
			var key = (member.Unit, member.Issuer);
			if (pending.TryAdd(key, member))
				order.Enqueue(key);
			else if (member.Stamp is BotLeaseStamp next &&
				(pending[key].Stamp is not BotLeaseStamp prior || next.Token > prior.Token ||
					(next.Token == prior.Token && next.Revision > prior.Revision)))
				pending[key] = member;
		}

		internal TransportEviction<TKey> Take()
		{
			var key = order.Dequeue();
			var member = pending[key];
			pending.Remove(key);
			return member;
		}

		internal void Clear()
		{
			order.Clear();
			pending.Clear();
		}
	}
}
