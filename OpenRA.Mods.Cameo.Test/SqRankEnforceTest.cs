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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>ARMY-ONE-ISSUER-01 B1 (row sq_rank_enforce; design 02 705f1711 + Fable review C1/N1-N3): the release-present duty map and its three refusals.</summary>
	[TestFixture]
	public sealed class SqRankEnforceTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		const string Bots = "mods/CA/Traits/BotModules/";
		const int None = DutyHold.NoSeq;

		static DutyHold Hold(ArmyDuty duty, int seq = None, bool core = false, int since = 0) => new(duty, seq, core, since);

		static bool Allows(DutyTakeSite site, ArmyDuty claimant, DutyHold holder, bool core = false, int seq = None, bool stale = false) =>
			DutyTakeRule.Refuse(site, claimant, core, seq, holder, stale) == null;

		// ---- design 02 table 1.1 x rule 1.2 (with C1) ----

		[Test]
		public void APoolTakeOfAnIdleOrUnheldUnitIsAlwaysAllowed()
		{
			foreach (ArmyDuty claimant in Enum.GetValues(typeof(ArmyDuty)))
				foreach (var site in new[] { DutyTakeSite.Pool, DutyTakeSite.OwnSquadPick, DutyTakeSite.Breaker })
				{
					Assert.That(Allows(site, claimant, Hold(ArmyDuty.Idle)), Is.True, claimant + " from Idle at " + site);
					Assert.That(Allows(site, claimant, Hold(ArmyDuty.None)), Is.True, claimant + " from no holder at " + site);
				}
		}

		[Test]
		public void APoolSiteRefusesOnlyAGuardLend()
		{
			foreach (ArmyDuty holder in Enum.GetValues(typeof(ArmyDuty)))
			{
				if (holder == ArmyDuty.GuardLend)
					continue;

				foreach (ArmyDuty claimant in Enum.GetValues(typeof(ArmyDuty)))
				{
					// SQUAD-FIRE-01: a unit that answers an attack is held at rank 4. Only a defence (rank 1-3) or the response itself takes it.
					if (holder == ArmyDuty.FireResponse && claimant is not (ArmyDuty.OwnBaseDefend or ArmyDuty.AllyDefend or ArmyDuty.FireResponse))
					{
						Assert.That(DutyTakeRule.Refuse(DutyTakeSite.Pool, claimant, false, None, Hold(holder), false), Is.EqualTo("fire_response"), claimant + " from " + holder);
						continue;
					}

					Assert.That(Allows(DutyTakeSite.Pool, claimant, Hold(holder)), Is.True, claimant + " from " + holder);
				}
			}
		}

		[Test]
		public void ALentUnitServesItsOwnOrderOrADefenderAndNobodyElse()
		{
			var lent = Hold(ArmyDuty.GuardLend, seq: 7);

			// 1.2.3 lend hand-over: the order the lend went to.
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.TeamPush, lent, seq: 7), Is.True);
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.PincerArm, lent, seq: 7), Is.True);

			// Another order, or no order, is refused.
			Assert.That(DutyTakeRule.Refuse(DutyTakeSite.Pool, ArmyDuty.TeamPush, false, 8, lent, false), Is.EqualTo("lent_to_order"));
			foreach (var other in new[] { ArmyDuty.StandaloneAttack, ArmyDuty.Raid, ArmyDuty.Stalemate, ArmyDuty.AttackLiveness, ArmyDuty.Idle })
				Assert.That(Allows(DutyTakeSite.Pool, other, lent), Is.False, other + " takes a lent unit");

			// A defender outranks the lend (today's draft-back).
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.OwnBaseDefend, lent), Is.True);
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.AllyDefend, lent), Is.True);

			// F3: an all-in is never refused, whatever the order.
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.AllIn, lent, seq: 9), Is.True);
		}

		[Test]
		public void ALendOfAClosedOrderGoesBackToTheGuardNotToAFreeForAll()
		{
			// N1: once its order closed the lend is stale; its own (old) Seq no longer takes it, only a defender or an all-in may until the sweep has moved it.
			var lent = Hold(ArmyDuty.GuardLend, seq: 7);
			Assert.That(DutyTakeRule.Refuse(DutyTakeSite.Pool, ArmyDuty.TeamPush, false, 7, lent, true), Is.EqualTo("lend_closed"));
			Assert.That(DutyTakeRule.Refuse(DutyTakeSite.Pool, ArmyDuty.StandaloneAttack, false, None, lent, true), Is.EqualTo("lend_closed"));
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.OwnBaseDefend, lent, stale: true), Is.True);
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.AllIn, lent, stale: true), Is.True);
		}

		[Test]
		public void Site7LeavesAnAllyDefenderInItsSquadUnlessTheCoreFalls()
		{
			var ally = Hold(ArmyDuty.AllyDefend);
			Assert.That(DutyTakeRule.Refuse(DutyTakeSite.OwnSquadPick, ArmyDuty.OwnBaseDefend, false, None, ally, false), Is.EqualTo("ally_defend"));
			Assert.That(Allows(DutyTakeSite.OwnSquadPick, ArmyDuty.OwnBaseDefend, ally, core: true), Is.True, "R1 core defence takes it");

			// Every other holder is taken as today (C1: B1 refuses only the ally defender here).
			foreach (var holder in new[] { ArmyDuty.OwnBaseDefend, ArmyDuty.TeamPush, ArmyDuty.PincerArm, ArmyDuty.AllIn, ArmyDuty.Stalemate, ArmyDuty.AttackLiveness,
				ArmyDuty.StandaloneAttack, ArmyDuty.Raid })
				Assert.That(Allows(DutyTakeSite.OwnSquadPick, ArmyDuty.OwnBaseDefend, Hold(holder)), Is.True, "site 7 from " + holder);
		}

		[Test]
		public void TheBreakerTakesFromEveryRankFiveToSevenHolderAndNeverFromADefender()
		{
			// Fable C1: no second stall test; a live, progressing team push is taken as today.
			foreach (var holder in new[] { ArmyDuty.TeamPush, ArmyDuty.PincerArm, ArmyDuty.AllIn, ArmyDuty.Stalemate, ArmyDuty.AttackLiveness, ArmyDuty.StandaloneAttack,
				ArmyDuty.Raid, ArmyDuty.Idle })
				Assert.That(Allows(DutyTakeSite.Breaker, ArmyDuty.Stalemate, Hold(holder, seq: 3)), Is.True, "breaker from " + holder);

			foreach (var holder in new[] { ArmyDuty.OwnBaseDefend, ArmyDuty.AllyDefend })
				Assert.That(DutyTakeRule.Refuse(DutyTakeSite.Breaker, ArmyDuty.Stalemate, false, None, Hold(holder), false), Is.EqualTo("defender"), "breaker from " + holder);

			Assert.That(Allows(DutyTakeSite.Breaker, ArmyDuty.Stalemate, Hold(ArmyDuty.OwnBaseDefend, core: true)), Is.False, "an R1 core defence most of all");
			Assert.That(Allows(DutyTakeSite.Breaker, ArmyDuty.Stalemate, Hold(ArmyDuty.GuardLend, seq: 3)), Is.False, "a lend serves its order");
		}

		[Test]
		public void AnAllInIsNeverRefused()
		{
			foreach (ArmyDuty holder in Enum.GetValues(typeof(ArmyDuty)))
				foreach (var site in new[] { DutyTakeSite.Pool, DutyTakeSite.OwnSquadPick, DutyTakeSite.Breaker })
				{
					// The one exception (SQUAD-FIRE-01): an all-in leaves an active fire response alone, as DutyArbiter.AllInMayTake does.
					if (holder == ArmyDuty.FireResponse)
						Assert.That(DutyTakeRule.Refuse(site, ArmyDuty.AllIn, false, None, Hold(holder), false), Is.EqualTo("fire_response"), "at " + site);
					else
						Assert.That(Allows(site, ArmyDuty.AllIn, Hold(holder, seq: 4)), Is.True, "all-in from " + holder + " at " + site);
				}
		}

		[Test]
		public void AStaleClaimHoldsNothing()
		{
			Assert.That(Allows(DutyTakeSite.Breaker, ArmyDuty.Stalemate, Hold(ArmyDuty.OwnBaseDefend), stale: true), Is.True);
			Assert.That(Allows(DutyTakeSite.OwnSquadPick, ArmyDuty.OwnBaseDefend, Hold(ArmyDuty.AllyDefend), stale: true), Is.True);
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.AllIn, Hold(ArmyDuty.FireResponse), stale: true), Is.True);
			Assert.That(Allows(DutyTakeSite.Pool, ArmyDuty.TeamPush, Hold(ArmyDuty.FireResponse), stale: true), Is.True);
		}

		[Test]
		public void StaleUsesTheOrderThenTheSquadThenTheLearnedTtl()
		{
			// An order claim: the order decides, the squad and the clock do not.
			Assert.That(DutyTakeRule.Stale(Hold(ArmyDuty.TeamPush, seq: 5), orderLive: true, squadKnown: true, squadStillLists: false, now: 99999, ttlTicks: 250), Is.False);
			Assert.That(DutyTakeRule.Stale(Hold(ArmyDuty.TeamPush, seq: 5), orderLive: false, squadKnown: true, squadStillLists: true, now: 0, ttlTicks: 6000), Is.True);

			// A squad claim: the squad decides.
			Assert.That(DutyTakeRule.Stale(Hold(ArmyDuty.AllyDefend), false, true, true, 99999, 250), Is.False);
			Assert.That(DutyTakeRule.Stale(Hold(ArmyDuty.AllyDefend), false, true, false, 0, 6000), Is.True);

			// Neither: the TTL, clamped to [250, 6000].
			Assert.That(DutyTakeRule.Stale(Hold(ArmyDuty.Raid, since: 100), false, false, false, 1600, 1500), Is.False);
			Assert.That(DutyTakeRule.Stale(Hold(ArmyDuty.Raid, since: 100), false, false, false, 1601, 1500), Is.True);
			Assert.That(DutyTakeRule.Stale(Hold(ArmyDuty.Raid, since: 0), false, false, false, 251, 10), Is.True, "below the floor = the floor");
			Assert.That(DutyTakeRule.Stale(Hold(ArmyDuty.Raid, since: 0), false, false, false, 6000, 99999), Is.False, "above the max = the max");
		}

		[Test]
		public void TheTtlKnobHasItsBoundsAndRegistryRow()
		{
			Assert.That(DutyTakeRule.TtlKnob, Is.EqualTo("sq.duty_claim_ttl_ticks"));
			Assert.That((DutyTakeRule.TtlPrior, DutyTakeRule.TtlFloor, DutyTakeRule.TtlMax), Is.EqualTo((1500, 250, 6000)));
			Assert.That(DutyTakeRule.ClampTtl(0), Is.EqualTo(250));
			Assert.That(DutyTakeRule.ClampTtl(9000), Is.EqualTo(6000));

			var registry = Source("packaging/learnables.yaml");
			Assert.That(registry, Does.Contain("\n    sq.duty_claim_ttl_ticks:\n        rank: 103\n"));
			Assert.That(registry, Does.Contain("        knob: SqDutyClaimTtlTicks\n        bounds: min=250,max=6000,safety_floor=250,unit=ticks\n        prior: 1500\n"));
			Assert.That(Regex.Matches(registry, @"\n        rank: 103\n").Count, Is.EqualTo(1));

			var map = Source(Bots + "SquadManagerBotModuleCA.RankEnforce.cs");
			Assert.That(map, Does.Contain("DutyTakeRule.ClampTtl(TeamLeadRaiderKnob(DutyTakeRule.TtlKnob, Info.SqDutyClaimTtlTicks, DutyTakeRule.TtlFloor, DutyTakeRule.TtlMax))"),
				"read once per game through IBotLearnedKnobs within the registry bounds");
		}

		// ---- pins: the switch, the map writes, the judged sites, the sweep ----

		[Test]
		public void B1IsOffInCodeAndArmedInTheSixGenericBlocks()
		{
			Assert.That(AblationIds.SqRankEnforce, Is.EqualTo("sq_rank_enforce"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCAInfo.RankEnforce.cs"), Does.Contain("public readonly bool SqRankEnforce = false;"));
			Assert.That(Regex.Matches(Source("packaging/ai.yaml"), @"\n\t\tSqRankEnforce: true\n").Count, Is.EqualTo(6), "armed in the six generic blocks, not in classic");

			var map = Source(Bots + "SquadManagerBotModuleCA.RankEnforce.cs");
			Assert.That(map, Does.Contain("internal bool SqRankEnforceOn => Info.SqRankEnforce && !ablateSqRankEnforce.Off(Player, AblationIds.SqRankEnforce);"));

			// Off = the rank rule writes and reads nothing. Only a running fire response may still refuse a claim or drop its own entry.
			Assert.That(Regex.Matches(map, @"dutyMap\[unit\.ActorID\] = ").Count, Is.EqualTo(3), "claim, to-pool and lend writes, each behind the switch");
			Assert.That(map, Does.Contain("if (unit == null || !DutyMayTakeFireResponse(unit, duty, core, seq, nameof(DutyMapClaim)))\n\t\t\t\treturn false;\n\n"
				+ "\t\t\tif (duty != ArmyDuty.FireResponse && DetachFireMember(unit))\n\t\t\t\tdutyMap.Remove(unit.ActorID);\n\n"
				+ "\t\t\tif (SqRankEnforceOn)\n\t\t\t{\n\t\t\t\tMembers.TryGet(unit, out var squad);\n\t\t\t\tdutyMap[unit.ActorID] = "), "claim");
			Assert.That(map, Does.Contain("if (DetachFireMember(unit))\n\t\t\t\tdutyMap.Remove(unit.ActorID);\n\n\t\t\tif (SqRankEnforceOn)\n\t\t\t\tdutyMap[unit.ActorID] = "), "to-pool");
			Assert.That(map, Does.Contain("if (unit == null || !SqRankEnforceOn)\n\t\t\t\treturn;\n\n\t\t\tdutyMap[unit.ActorID] = (new DutyHold(ArmyDuty.GuardLend,"), "lend");
			Assert.That(map, Does.Contain("if (!FireTakeBlocks(unit, claimant, core))\n\t\t\t\treturn true;"), "no fire response on the unit = no refusal");

			// Fire units exist only while squad fire is on, so with that row off as well nothing above does anything.
			var fire = Source(Bots + "SquadManagerBotModuleCA.SquadFire.cs");
			Assert.That(fire, Does.Contain("bool FireUnitsOwn(Actor unit) => fireUnits.TryGetValue(unit, out var response) && World.WorldTick < response.Expiry;"));
			Assert.That(fire, Does.Contain("unit != null && FireUnitsOwn(unit) && SquadFireRulesCA.RankBlocks(claimant, core);"));
			Assert.That(fire, Does.Contain("bool DetachFireMember(Actor unit)\n\t\t{\n\t\t\tif (!fireUnits.Remove(unit, out var response))\n\t\t\t\treturn false;"), "a unit without a fire response loses nothing");
			Assert.That(fire, Does.Contain("void FireResponseTick(IBot bot)\n\t\t{\n\t\t\tif (!SquadFireOn)\n\t\t\t\treturn;"));
			Assert.That(Regex.Matches(fire, @"StartFireResponse\(").Count, Is.EqualTo(2), "the definition and the one call in FireResponseTick");
			Assert.That(Regex.Matches(fire, @"fireUnits\.Add\(").Count, Is.EqualTo(1));
			Assert.That(fire, Does.Contain("fireUnits.Add(member.Actor, response);\n\t\t\t\tdutyMap[id] = (new DutyHold(ArmyDuty.FireResponse,"), "the fire response writes its own duty only");
			Assert.That(map, Does.Contain("if (unit != null && SqRankEnforceOn)\n\t\t\t\tdutyMap.Remove(unit.ActorID);"));
			Assert.That(map, Does.Contain("if (unit == null || !SqRankEnforceOn || !dutyMap.TryGetValue(unit.ActorID, out var entry))\n\t\t\t\treturn true;"));
			Assert.That(map, Does.Contain("void DutyMapSweep()\n\t\t{\n\t\t\tif (!SqRankEnforceOn)\n\t\t\t\treturn;"));
			Assert.That(map, Does.Not.Contain("[Conditional"), "the map is release-present; only the DEV ledger is conditional");
		}

		[Test]
		public void TheSwitchIsRegisteredWithItsEffectClassAndGroup()
		{
			var switches = Fixture("increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  sq_rank_enforce: restraint "));
			Assert.That(switches, Does.Contain("\n  sq_rank_enforce:                   # ARMY-ONE-ISSUER-01 B1"));
			Assert.That(switches, Does.Contain("\n    SquadManagerBotModuleCA:\n      SqRankEnforce: true\n"));
		}

		[Test]
		public void EveryLedgerHookHasItsMapWrite()
		{
			// Design 02 table 1.1: the 14 claim sites, plus the release, to-pool, lend, split and heartbeat hooks (N2: the lend write at ArmyGuardLendTo).
			var main = Source(Bots + "SquadManagerBotModuleCA.cs");
			foreach (var pair in new[]
			{
				("\"m13_response\" : \"protect_request\", new[] { u });\n", "DutyMapClaim(ArmyDuty.OwnBaseDefend, DutyHold.NoSeq, false, u);"),
				("\"harass_squad\", new[] { unit });\n", "DutyMapClaim(ArmyDuty.Raid, DutyHold.NoSeq, false, unit);"),
				("\"defence_over\", new[] { u });\n", "DutyMapRelease(u);"),
				("\"guerrilla_squad\", new[] { u });\n", "DutyMapClaim(ArmyDuty.Raid, DutyHold.NoSeq, false, u);"),
				("\"defender_to_pool\", new[] { u });\n", "DutyMapToPool(u);"),
				("\"squad_dismissed_\" + squad.Type, squad.Units);\n", "DutyMapToPool(squad.Units);"),
				("\"squad_kicked_unit\", new[] { actor });\n", "DutyMapToPool(actor);"),
				("\"m13_response_released\", new[] { u });\n", "DutyMapToPool(u);"),
				("\"m13_urgent_wave\", roster);\n", "DutyMapClaim(ArmyDuty.AttackLiveness, DutyHold.NoSeq, false, roster);"),
				("\"new_unit\", new[] { a });\n", "DutyMapToPool(a);"),
				("\"own_attacked_pool\", new[] { u });\n", "DutyMapClaim(ArmyDuty.OwnBaseDefend, DutyHold.NoSeq, false, u);"),
				("LedgerHeartbeat(\"squad_handed_off\", a);\n", "DutyMapRelease(a);"),
			})
				Assert.That(main, Does.Match(Regex.Escape(pair.Item1) + @"\t+" + Regex.Escape(pair.Item2)), pair.Item2);

			// M2-e E2: the pool half of the heartbeat moved into PoolReap (SquadManagerBotModuleCA.IdlePool.cs); the release hook is the same.
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.IdlePool.cs"), Does.Match(Regex.Escape("LedgerHeartbeat(\"pool_claimed_by_other\", u.Actor);\n") + @"\t+" + Regex.Escape("DutyMapRelease(u.Actor);")), "heartbeat pool release");

			Assert.That(main, Does.Contain("DutyMapClaim(waveDuty, waveSeq, false, assaultUnits);"), "site 2");
			Assert.That(main, Does.Contain("DutyMapSweep();\n\t\t\tStalemateTick(bot);"), "N1 sweep before the breaker and the team pass");

			Assert.That(Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs"), Does.Contain("DutyMapClaim(joinDuty, order.Seq, false, taken);"), "site 1");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.PincerPush.cs"), Does.Contain("DutyMapClaim(ArmyDuty.PincerArm, order.Seq, false, armSquad.Units);"), "site 3");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.PincerPush.cs"), Does.Contain("DutyMapClaim(ArmyDuty.PincerArm, order.Seq, false, half.Units);"), "split");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.Stalemate.cs"), Does.Contain("DutyMapClaim(ArmyDuty.Stalemate, DutyHold.NoSeq, false, a);"), "site 4");
			var p02 = Source(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(Regex.Matches(p02, @"DutyMapClaim\(ArmyDuty\.OwnBaseDefend, DutyHold\.NoSeq, ownR1, (u|unit)\);").Count, Is.EqualTo(3), "sites 6 and 7");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.DefendAlly.cs"), Does.Contain("DutyMapClaim(ArmyDuty.AllyDefend, DutyHold.NoSeq, false, draftable[i]);"), "site 10");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.DefendTwo.cs"), Does.Contain("DutyMapClaim(ArmyDuty.AllyDefend, DutyHold.NoSeq, false, u);"), "site 11");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.V07Defend.cs"), Does.Contain("DutyMapClaim(ArmyDuty.AllyDefend, DutyHold.NoSeq, false, u);"), "site 12");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.AggTeam.cs"), Does.Contain("DutyMapToPool(released);"));
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.GuardLend.cs"), Does.Contain("DutyMapLend(order.Seq, u.Actor);"), "N2 lend write");
		}

		[Test]
		public void OnlyTheFourTakingSitesAreJudged()
		{
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.Pipeline02.cs"),
				Does.Contain("DutyMayTake(DutyTakeSite.OwnSquadPick, ArmyDuty.OwnBaseDefend, ownR1, DutyHold.NoSeq, u.Actor, nameof(ArbiterProtectOwn))"), "site 7");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.Pipeline02.cs"), Does.Contain("var ownR1 = priority == DefendPriority.P0OwnBaseFalls;"));
			var stalemate = Source(Bots + "SquadManagerBotModuleCA.Stalemate.cs");
			Assert.That(stalemate, Does.Contain("DutyMayTake(DutyTakeSite.Pool, ArmyDuty.Stalemate, false, DutyHold.NoSeq, u.Actor, nameof(StalematePool))"), "site 4, pool entries");
			Assert.That(stalemate, Does.Contain("DutyMayTake(DutyTakeSite.Breaker, ArmyDuty.Stalemate, false, DutyHold.NoSeq, u.Actor, nameof(StalematePool))"), "site 4, squad entries");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs"),
				Does.Contain("DutyMayTake(DutyTakeSite.Pool, joinDuty, false, order.Seq, u.Actor, nameof(TeamLeadMergeIntoGatherSquad))"), "site 1");
			Assert.That(Source(Bots + "SquadManagerBotModuleCA.cs"),
				Does.Contain("DutyMayTake(DutyTakeSite.Pool, ArmyDuty.AttackLiveness, false, DutyHold.NoSeq, u.Actor, nameof(TryM13UrgentAttack))"), "site 5");

			var judged = 0;
			foreach (var f in new[] { "SquadManagerBotModuleCA.cs", "SquadManagerBotModuleCA.Pipeline02.cs", "SquadManagerBotModuleCA.Stalemate.cs", "SquadManagerBotModuleCA.TeamLead.cs" })
				judged += Regex.Matches(Source(Bots + f), @"DutyMayTake\(DutyTakeSite\.").Count;
			Assert.That(judged, Is.EqualTo(5));
		}

		[Test]
		public void TheAttackWaveJudgesItsPoolTakeAndPutsTheRefusedLendsBack()
		{
			// Fable F1: an order can close in TeamLeadTick and AggTeamTick launch the same tick; the wave must not relabel a lend it may not take.
			var main = Source(Bots + "SquadManagerBotModuleCA.cs");
			var keep = main.IndexOf("var dutyKeep = DutyWaveKeep(TeamLeadOpenOrder());", StringComparison.Ordinal);
			var lists = main.IndexOf("var artilleryUnits = unitsHangingAroundTheBase.Where(u => IsArtilleryUnit(u.Actor)).ToList();", StringComparison.Ordinal);
			var back = main.IndexOf("if (dutyKeep != null)\n\t\t\t\t\tunitsHangingAroundTheBase.AddRange(dutyKeep);", StringComparison.Ordinal);
			Assert.That(keep, Is.GreaterThan(0));
			Assert.That(lists, Is.GreaterThan(keep), "set aside before the wave's lists are built");
			Assert.That(back, Is.GreaterThan(lists), "put back after the pool is cleared");

			var map = Source(Bots + "SquadManagerBotModuleCA.RankEnforce.cs");
			Assert.That(map, Does.Contain("if ((!SqRankEnforceOn || dutyLent.Count == 0) && fireResponses.Count == 0)\n\t\t\t\treturn null;"), "no lend or fire response: no pool walk");
			Assert.That(map, Does.Contain("DutyMayTake(DutyTakeSite.Pool, duty, false, seq, u.Actor, nameof(CreateAttackForce))"));

			// Fable S1: a closed lend never goes into the M13 response or intent squad.
			Assert.That(map, Does.Contain("if (guard == null || !guard.IsValid || ReferenceEquals(guard, m13ResponseSquad) || ReferenceEquals(guard, m13IntentSquad))"));
		}

		[Test]
		public void ARefusalIsARateLimitedDecisionRow()
		{
			var map = Source(Bots + "SquadManagerBotModuleCA.RankEnforce.cs");
			Assert.That(map, Does.Contain(".Str(\"topic\", \"duty_refuse\")"));
			Assert.That(map, Does.Contain("if (dutyRefuseLogged.TryGetValue(key, out var last) && now - last < 250)\n\t\t\t\treturn;"));
			Assert.That(map, Does.Contain("if (!DecisionLogOn)\n\t\t\t\treturn;"));
		}

		[Test]
		public void AClosedLendReturnsToTheGuard()
		{
			var map = Source(Bots + "SquadManagerBotModuleCA.RankEnforce.cs");
			Assert.That(map, Does.Contain("bool DutyOrderLive(int seq) => seq != DutyHold.NoSeq && teamLeadTeam?.Order is { } o && o.Seq == seq && !o.Cancelled;"));
			Assert.That(map, Does.Contain("guard ??= GetSquadOfType(SquadCAType.Protection);"));
			Assert.That(map, Does.Contain("unitsHangingAroundTheBase.RemoveAt(at);\n\t\t\t\tguard.Units.Add(u);"));
			Assert.That(map, Does.Contain("DutyMapClaim(ArmyDuty.OwnBaseDefend, DutyHold.NoSeq, false, u.Actor);"));
		}
	}
}
