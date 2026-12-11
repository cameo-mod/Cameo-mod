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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	// ARMY-ONE-ISSUER-01 B2 (row sq_one_issuer; design 02 section 2): the order gate drops an order of a LISTED issuer (OneIssuerRule.JudgedIssuers) for a unit that a
	// squad-manager duty holds at a rank the issuer may not take. Evaluation reads only (a deferred order leaves no trace); the count and the rate-limited row are written by
	// GateRecord. Every other issuer is not judged here: its lease decides, as before. The squad manager's own orders are never refused by this check.
	public sealed partial class ModularBot
	{
		// The duty views of this player (the squad-manager blocks), resolved once; the enabled one answers OneIssuerOn.
		IBotDutyView[] dutyViews;
		readonly Dictionary<(string Issuer, uint Unit), int> dutyHeldLogged = new();

		/// <summary>B2: orders (members) dropped at the gate because a squad-manager duty holds the unit (reason duty_held:&lt;duty&gt;).</summary>
		public int DutyHeldOrders { get; private set; }

		/// <summary>Null = not judged or allowed; otherwise the refusal reason. An unlisted issuer costs one prefix compare and no allocation.</summary>
		string DutyHeldBy(string issuer, Actor unit)
		{
			var issuerType = OneIssuerRule.JudgedTypeOf(issuer);
			if (issuerType == null)
				return null;

			dutyViews ??= player.PlayerActor.TraitsImplementing<IBotDutyView>().ToArray();
			foreach (var view in dutyViews)
				if (view.OneIssuerOn)
					return view.TryGetDuty(unit, out var hold) ? OneIssuerRule.Refuse(issuerType, hold) : null;

			return null;
		}

		/// <summary>RECORD for B2: counted for every dropped member; one decision row per (issuer, unit) per 250 ticks.</summary>
		void RecordDutyHeld(string issuer, Actor unit, string why)
		{
			DutyHeldOrders++;
			if (decisionHub?.Decisions.Enabled != true)
				return;

			var now = world.WorldTick;
			var key = (issuer ?? "?", unit.ActorID);
			if (dutyHeldLogged.TryGetValue(key, out var last) && now - last < 250)
				return;

			if (dutyHeldLogged.Count >= 512)
				dutyHeldLogged.Clear();

			dutyHeldLogged[key] = now;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", now, "unit_lease")
				.Str("topic", "duty_held")
				.Str("reason", why)
				.Str("issuer", issuer ?? "?")
				.Long("actor_id", unit.ActorID)
				.Str("actor", unit.Info.Name)
				.Int("count", DutyHeldOrders));
		}
	}
}
