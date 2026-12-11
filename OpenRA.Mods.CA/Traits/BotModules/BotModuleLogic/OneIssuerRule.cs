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

using System;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>
	/// ARMY-ONE-ISSUER-01 B2 (row sq_one_issuer): the squad manager's view of its duty map for the order gate (Cameo's ModularBot). Read only.
	/// </summary>
	public interface IBotDutyView
	{
		/// <summary>Row sq_one_issuer is in force for this bot: its own switch, the module enabled, and B1 (sq_rank_enforce) on, since without B1's map there is nothing to judge (N3).</summary>
		bool OneIssuerOn { get; }

		/// <summary>The unit's current squad-manager duty; false when it has none or its claim is stale (same stale test as B1).</summary>
		bool TryGetDuty(Actor unit, out DutyHold hold);
	}

	/// <summary>
	/// B2 (design 02 section 2, Q1-Q2 rulings): the order gate judges ONLY the issuers on an explicit list; today that is SendUnitToAttackBotModule, whose orders rank as a
	/// StandaloneAttack (6). A unit held by a squad-manager duty it may not take is refused (the order is dropped, reason duty_held:&lt;duty&gt;); an idle pool unit passes. Every other
	/// module is not judged here (its lease decides). The squad manager's own orders are never refused by B2. Pure.
	/// </summary>
	public static class OneIssuerRule
	{
		/// <summary>The judged issuer types (BotIssuer.TypeOf of the issuer name). The Frans commanders are not live in the generic stack (Q1) and are not on it.</summary>
		public static readonly string[] JudgedIssuers = { "SendUnitToAttackBotModule" };

		/// <summary>The duty a judged issuer's order claims.</summary>
		public const ArmyDuty IssuerDuty = ArmyDuty.StandaloneAttack;

		/// <summary>The identity of a judged issuer's claim: never equal to a squad-manager claim (whose identity is an order Seq or -1), so a StandaloneAttack wave of the squad manager is another claim of equal rank and is not taken.</summary>
		public const long IssuerIdentity = long.MinValue;

		public static bool Judged(string issuerType) => issuerType != null && Array.IndexOf(JudgedIssuers, issuerType) >= 0;

		/// <summary>
		/// The listed type of an issuer name ("Type" or "Type@ordinal", as BotIssuer.TypeOf), or null when the issuer is not listed. No allocation: the order gate asks this for
		/// every judged member of every module's orders.
		/// </summary>
		public static string JudgedTypeOf(string issuer)
		{
			if (issuer == null)
				return null;

			foreach (var t in JudgedIssuers)
				if (issuer.StartsWith(t, StringComparison.Ordinal) && (issuer.Length == t.Length || issuer[t.Length] == '@'))
					return t;

			return null;
		}

		/// <summary>Null = the order passes for this unit; otherwise the refusal reason "duty_held:&lt;duty&gt;".</summary>
		public static string Refuse(string issuerType, DutyHold holder)
		{
			if (!Judged(issuerType) || holder.Duty == ArmyDuty.None || holder.Duty == ArmyDuty.Idle)
				return null;

			return DutyArbiter.MayTake(new DutyArbiter.DutyClaim(IssuerDuty, IssuerIdentity), new DutyArbiter.DutyClaim(holder.Duty, holder.Seq, holder.Core))
				? null : "duty_held:" + holder.Duty;
		}
	}
}
