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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ATTACK-NET-PUBLISH-01 part B1: the local-hit draft under the net-fight test, and a ready pool offered to the publish first (G1 t8114).</summary>
	[TestFixture]
	public sealed class AttackNetGuard01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";
		const int Check = 100;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void G1At8114TheReleasedGuardIsOfferedToThePublishFirst()
		{
			// Ten units released at t8114 (above the bar of nine); the draft came at t8136. The last publish pass was before the release.
			Assert.That(AttackNetGuardCA.OfferHolds(8136, 8114, 8086, Check), Is.True, "no publish pass has looked at the released guard yet");
			Assert.That(AttackNetGuardCA.OfferHolds(8190, 8114, 8186, Check), Is.False, "the publish pass ran and said no: the guard may draft");
			Assert.That(AttackNetGuardCA.OfferHolds(8313, 8114, 8086, Check), Is.True, "age 199");
			Assert.That(AttackNetGuardCA.OfferHolds(8314, 8114, 8086, Check), Is.False, "age 200, no pass: the offer ends at the deadline");
			Assert.That(AttackNetGuardCA.OfferHolds(8136, -1, 8086, Check), Is.False, "no guard was released");
		}

		[Test]
		public void ADraftThatCannotWinStaysInThePool()
		{
			// One 500-credit unit against 1,860 of attackers with 600 of defence there: it would go in alone and die.
			Assert.That(AttackNetGuardCA.Draft(1, false, false, 1860, 600, 500, AttackNetCA.Prior), Is.EqualTo(0));
			Assert.That(AttackNetGuardCA.Draft(3, false, false, 1860, 600, 1500, AttackNetCA.Prior), Is.EqualTo(3), "defence plus draft beats the attackers");
			Assert.That(AttackNetGuardCA.Draft(3, false, false, 1860, 600, 1500, 1600), Is.EqualTo(0), "a higher learned margin asks for more");
		}

		[Test]
		public void ACoreBuildingABlindHitAndAnEmptyDraftAreUnchanged()
		{
			Assert.That(AttackNetGuardCA.Draft(1, true, false, 9000, 0, 500, AttackNetCA.Prior), Is.EqualTo(1), "a core building keeps its draft");
			Assert.That(AttackNetGuardCA.Draft(2, false, true, 0, 0, 1000, AttackNetCA.Prior), Is.EqualTo(2), "no attacker seen: the blind draft of row 21");
			Assert.That(AttackNetGuardCA.Draft(0, false, false, 9000, 0, 0, AttackNetCA.Prior), Is.EqualTo(0));
		}

		[Test]
		public void AnOfferHoldsEveryNonCoreDraftABlindOneToo()
		{
			Assert.That(AttackNetGuardCA.Decide(2, false, true, true, 0, 0, 1000, AttackNetCA.Prior), Is.EqualTo(0), "the offer comes before the blind draft");
			Assert.That(AttackNetGuardCA.Decide(3, false, true, false, 1860, 600, 1500, AttackNetCA.Prior), Is.EqualTo(0), "and before a draft that would win");
			Assert.That(AttackNetGuardCA.Decide(1, true, true, false, 9000, 0, 500, AttackNetCA.Prior), Is.EqualTo(1), "a core building is never held");
			Assert.That(AttackNetGuardCA.Decide(2, false, false, true, 0, 0, 1000, AttackNetCA.Prior), Is.EqualTo(2), "no offer: the blind draft of row 21 stands");
			Assert.That(AttackNetGuardCA.Decide(1, false, false, false, 1860, 600, 500, AttackNetCA.Prior), Is.EqualTo(0), "no offer: the net test decides");
		}

		[Test]
		public void TheLocalHitDraftAsksAfterItsSizeIsKnown()
		{
			var hit = Source(Bots + "SquadManagerBotModuleCA.DefendAlly.cs");
			var size = hit.IndexOf("toDraft = LocalHitLimit(friendly, attacker, protectSq, draftable, limit, ref covered, out var attack);", StringComparison.Ordinal);
			var net = hit.IndexOf("toDraft = AttackNetGuardDraft(friendly, attacker, protectSq, attack, covered, draftable, toDraft);", StringComparison.Ordinal);
			Assert.That(size, Is.GreaterThanOrEqualTo(0));
			Assert.That(net, Is.GreaterThan(size));
			Assert.That(hit, Does.Contain("toDraft = AttackNetGuardDraft(friendly, attacker, protectSq, attack, covered, draftable, toDraft);\n\t\t\t\t\tLocalHitRow(attack, covered, limit, toDraft, attacker == null);"), "the local_hit row reports the final draft");
			Assert.That(net, Is.LessThan(hit.IndexOf("protectSq ??= RegisterNewSquad(bot, SquadCAType.Protection, attacker);", StringComparison.Ordinal)), "before the guard squad is formed");

			var own = Source(Bots + "SquadManagerBotModuleCA.AttackNetGuard.cs");
			Assert.That(own, Does.Contain("if (!AttackNetOn || toDraft <= 0)\n\t\t\t\treturn toDraft;"), "the switch of part A; off = row 21 alone");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.AttackNet.cs"), Does.Contain("AttackNetNotePass(site, now);"));
			Assert.That(own, Does.Contain("if (guard != null && (guard.M13Response || ReferenceEquals(guard, m13ResponseSquad)))\n\t\t\t\treturn toDraft;"), "the team response squad keeps its own rule");
			Assert.That(own, Does.Contain("AttackNetGuardCA.OfferHolds(now, attackNetReleaseTick, attackNetPublishPass, Info.TeamLeadCheckTicks)\n\t\t\t\t&& TeamLeadIsLeader && TeamLeadOpenOrder() == null && !WaveBelowMinimum();"), "the cheap clock first, then only a pool the publish could send");
			var release = Source(Bots + "SquadManagerBotModuleCA.cs");
			Assert.That(release, Does.Contain("\t\t\t\t\t\tfarFromHome.Add(u);\n\t\t\t\t\telse\n\t\t\t\t\t\tAttackNetNoteRelease(World.WorldTick);"),
				"only a defender that goes back to the pool at home starts an offer: not one sent to another squad, not one walking home");
			Assert.That(System.Text.RegularExpressions.Regex.Matches(release, @"AttackNetNoteRelease\(").Count, Is.EqualTo(1));
			Assert.That(own, Does.Contain("if (AttackNetOn && !AttackNetGuardCA.OfferHolds(now, attackNetReleaseTick, attackNetPublishPass, Info.TeamLeadCheckTicks))\n\t\t\t\tattackNetReleaseTick = now;"), "a running offer is not restarted");
		}
	}
}
