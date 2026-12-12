#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// M2-e E3 (M2E_LANES_IDLE_TRISTATE_DESIGN_01 section 3): the Beacon lane. The module needs a World, so these are source pins (say so in the gate report); the pure parts it uses
	// (Settle, BoundDeferred, the Idle-yields claim) are run in BotQualifySettleTest and BotIdleYieldTest.
	[TestFixture]
	public sealed class BotBeaconLaneTest
	{
		static string Source() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/BeaconResponderBotModule.cs")).Replace("\r\n", "\n");

		static string Body(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text[a..b];
		}

		[Test]
		public void TheCombatResponseClaimsEachUnitBeforeItLeavesThePoolAndOrdersOnlyClaimedUnits()
		{
			var combat = Body(Source(), "void CombatResponse(IBot bot, CPos cell, int threat)", "void SupportResponse(");
			var claim = combat.IndexOf("if (!BotUnitLeases.TryClaim(leases, u.Actor, LeaseOwner, BotLeasePurpose.Beacon, ResponderLeaseTicks, out var token))\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			var remove = combat.IndexOf("idlePool.Remove(u);", StringComparison.Ordinal);
			var order = combat.IndexOf("bot.QueueOrder(", StringComparison.Ordinal);
			Assert.That(claim, Is.GreaterThan(0), "a refused claim skips the unit: it stays in the pool and gets no order");
			Assert.That(claim, Is.LessThan(remove), "claimed before it leaves the pool");
			Assert.That(remove, Is.LessThan(order));
			Assert.That(combat, Does.Contain("if (claimed.Count == 0)\n\t\t\t\treturn;"), "no claimed unit = no order");
			Assert.That(combat, Does.Contain("groupedActors: claimed.Select(u => u.Actor).ToArray()"), "only claimed units are ordered");
			Assert.That(combat, Does.Contain("responderTokens[u.Actor] = token;"), "the token of the claim is kept for the heartbeat and the release");
		}

		[Test]
		public void TheHeartbeatSettlesTheCapturedLeaseWhenMissionCallersIsOnAndRenewsLikeBeforeWhenItIsOff()
		{
			var hb = Body(Source(), "void HeartbeatResponders(IBotUnitLeases leases)", "void EndResponderClaim(");
			Assert.That(hb, Does.Contain("if (!leases.MissionCallers || !responderTokens.TryGetValue(r.Actor, out var token) || token == 0)\n\t\t\t\t{\n\t\t\t\t\tleases.TryClaim(r.Actor, LeaseOwner, BotLeasePurpose.Beacon, ResponderLeaseTicks);"), "off or no token: the old renewal");
			Assert.That(hb, Does.Contain("BotMissionLease.Settle(leases, r.Actor, LeaseOwner, token, BotLeasePurpose.Beacon, ResponderLeaseTicks, verdict)"));
			Assert.That(hb, Does.Contain("BotMissionLease.BoundDeferred("), "K3: a deferred beat is bounded");
			Assert.That(hb, Does.Contain("!r.Actor.IsInWorld ? BotQualify.Deferred"), "out of the world defers, it does not release");
			Assert.That(hb, Does.Contain("(gone ??= new List<(UnitWposWrapper, bool)>()).Add((r, !r.Actor.IsDead && leases.LeaseOf(r.Actor) == null));"), "K1: refused renewal: held by another or dead = dropped; alive and unheld = back to the pool");
			Assert.That(hb, Does.Contain("EndResponderClaim(leases, r.Actor);\n\t\t\t\tif (!unitCannotBeOrdered(r.Actor) && idlePool != null && idlePool.All(u => u.Actor != r.Actor))\n\t\t\t\t\tidlePool.Add(r);"), "released before the pool add, same rule as the release loop");
			Assert.That(Source(), Does.Contain("HeartbeatResponders(leases);"));
			Assert.That(Source(), Does.Contain("public readonly int ResponderDeferredBound = 3;"));
		}

		[Test]
		public void TheClaimEndsExactlyBeforeTheUnitEntersThePool()
		{
			var text = Source();
			var release = Body(text, "foreach (var r in responders.Where(u =>", "void Respond(IBot bot");
			var end = release.IndexOf("EndResponderClaim(leases, r.Actor);", StringComparison.Ordinal);
			var add = release.IndexOf("idlePool.Add(r);", StringComparison.Ordinal);
			Assert.That(end, Is.GreaterThan(0));
			Assert.That(end, Is.LessThan(add), "release, then adopt: the unit is never unleased between them");

			var endBody = Body(text, "void EndResponderClaim(", "void CombatResponse(");
			Assert.That(endBody, Does.Contain("if (leases == null || !leases.ExactReleases)\n\t\t\t\treturn;"), "row off = the claim expires as before");
			Assert.That(endBody, Does.Contain("leases.Release(actor, LeaseOwner, token);"), "by the captured token");
			Assert.That(endBody, Does.Contain("BotMissionLease.EndExact(leases, actor, LeaseOwner, BotLeasePurpose.Beacon);"), "no token: by purpose");
		}
	}
}
