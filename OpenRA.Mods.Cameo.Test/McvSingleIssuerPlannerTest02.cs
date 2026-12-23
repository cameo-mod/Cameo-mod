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
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// M2-d commit 3a (M2D_MCV_SINGLE_ISSUER_COMMIT_PLAN_01 section 3a): the planner as a single-issuer answer provider behind the registry switch
	/// McvSingleIssuer (off in code). Fable conditions C1 (book and lease never drift), C3 (the lease lives at drain time), C4 (parting lease), and the
	/// engine review's M1 (state follows the MCV, not the receipt) and M2 (no revoke for the same answer). Pure where possible, source pins for the wiring.
	/// </summary>
	[TestFixture]
	public sealed class McvSingleIssuerPlannerTest02
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Bots(string file) => Source("mods/Cameo/Traits/BotModules/" + file);

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text.Substring(a, b - a);
		}

		static CPos C(int x, int y) => new(x, y);

		const string Manager = "McvExpansionManagerBotModule@0";
		static readonly HashSet<string> Emergency = ["SquadManagerBotModuleCA"];

		// A lease service over the production lease table, one unit (key 1), the clock set by the test.
		sealed class Leases : IBotUnitLeases
		{
			public readonly BotLeaseTable<int> Table = new(true);
			public int Tick;
			public bool On;
			public int Renews;

			public bool MissionCallers => On;

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks) => TryClaim(actor, owner, purpose, ticks, out _);

			public bool TryClaim(Actor actor, string owner, BotLeasePurpose purpose, int ticks, out long token) =>
				Table.TryClaim(1, owner, purpose, Tick, ticks, out token);

			public bool TryRenewExpected(Actor actor, string owner, long expectedToken, BotLeasePurpose purpose, int ticks)
			{
				Renews++;
				return Table.TryRenewExpected(1, owner, expectedToken, purpose, Tick, ticks);
			}

			public bool BeginMission(Actor actor, string owner, long expectedToken, int ticks, out int revision) =>
				Table.BeginMission(1, owner, expectedToken, Tick, ticks, out revision);

			public BotLease? LeaseOf(Actor actor) => Table.LeaseOf(1, Tick);
			public void Release(Actor actor, string owner) => Table.Release(1, owner);
			public bool Release(Actor actor, string owner, long token) => Table.Release(1, owner, token, Tick);
			public bool IsClaimedByOther(Actor actor, string owner) => Table.IsClaimedByOther(1, owner, Tick);
			public bool Preempt(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Preempt(1, owner, purpose, Tick, ticks); return true; }
			public bool Transfer(Actor actor, string owner, BotLeasePurpose purpose, int ticks) { Table.Transfer(1, owner, purpose, Tick, ticks); return true; }
			public long TransferLease(Actor actor, string expectedOwner, long expectedToken, string newOwner, BotLeasePurpose purpose, int ticks) =>
				Table.Transfer(1, expectedOwner, expectedToken, newOwner, purpose, Tick, ticks);
		}

		// ---- K1: the Via thinning (pure) ----------------------------------------------------------------------------------------------------------------

		[Test]
		public void ViaThinsStraightSafeLegs()
		{
			// An L-shaped route of 12 waypoints; only axis-parallel legs are safe (cutting the corner crosses a zone). Only the corner stays.
			var wps = new List<CPos>();
			for (var x = 1; x <= 6; x++)
				wps.Add(C(x, 0));
			for (var y = 1; y <= 6; y++)
				wps.Add(C(6, y));

			Assert.That(wps, Has.Count.EqualTo(12));
			static bool AxisLeg(CPos a, CPos b) => a.X == b.X || a.Y == b.Y;
			Assert.That(McvViaThin.Thin(wps, C(0, 0), C(6, 6), AxisLeg), Is.EqualTo(new[] { C(6, 0) }), "12 to 1");
			Assert.That(McvViaThin.TryPlanVia(wps, C(0, 0), C(6, 6), AxisLeg, out var via), Is.True);
			Assert.That(via, Is.EqualTo(new[] { C(6, 0) }));

			Assert.That(McvViaThin.Thin(wps, C(0, 0), C(6, 6), (a, b) => true), Is.Empty, "every leg safe: the manager drives straight to the site");
			Assert.That(McvViaThin.Thin(wps, C(0, 0), C(6, 6), (a, b) => false), Is.EqualTo(wps), "no leg safe: every waypoint stays, in order");
			Assert.That(McvViaThin.Thin(new List<CPos>(), C(0, 0), C(6, 6), (a, b) => false), Is.Empty);
			Assert.That(McvViaThin.Thin(null, C(0, 0), C(6, 6), (a, b) => false), Is.Empty);
		}

		[Test]
		public void NineUnthinnableWaypointsTakeNextRung()
		{
			// A zig-zag where only neighbouring waypoints see each other: nothing can go, and 9 > MaxPlanVia (8).
			var wps = Enumerable.Range(1, 9).Select(i => C(i, i % 2)).ToList();
			static bool Neighbours(CPos a, CPos b) => Math.Abs(a.X - b.X) <= 1;
			Assert.That(McvViaThin.Thin(wps, C(0, 1), C(10, 1), Neighbours), Has.Count.EqualTo(9));
			Assert.That(McvViaThin.TryPlanVia(wps, C(0, 1), C(10, 1), Neighbours, out var via), Is.False, "not reachable on this ask");
			Assert.That(via.IsDefaultOrEmpty, Is.True, "never truncated: no partial Via");

			Assert.That(McvViaThin.TryPlanVia(wps.Take(8).ToList(), C(0, 1), C(9, 0), Neighbours, out var eight), Is.True);
			Assert.That(eight.Length, Is.EqualTo(BotMcvPlan.MaxPlanVia), "exactly the cap is allowed");

			// The planner refuses such a field like one without a safe route, and the next field is tried; with none left the 3b ladder takes the next rung (McvLadderTest).
			var site = Section(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), "CPos? IBotMcvExpansionSiteProvider.McvExpansionSite(Actor mcv)", "bool ScalingDeployCellExists(");
			Assert.That(site, Does.Contain("if (capture && safe != null && !McvPlanVia(safe, mcv, s.Center, safeRoute, out planVia))\n\t\t\t\t{\n\t\t\t\t\trejected.Add(s.Index);"));
			var k1 = site.IndexOf("!McvPlanVia(", StringComparison.Ordinal);
			Assert.That(k1, Is.GreaterThan(site.IndexOf("!McvSafeRoute(safe, mcv, s.Center, true, out safeRoute)", StringComparison.Ordinal)), "after the safe route");
			Assert.That(k1, Is.LessThan(site.IndexOf("RecordMcvSiteCandidate(mcv, s, tick);", StringComparison.Ordinal)), "before any hand-out bookkeeping, grant or claim");
		}

		[Test]
		public void ViaNeverExceedsMax()
		{
			var legRules = new Func<CPos, CPos, bool>[]
			{
				(a, b) => true,
				(a, b) => false,
				(a, b) => (a.X + b.X) % 3 == 0,
				(a, b) => Math.Abs(a.X - b.X) <= 2,
			};

			foreach (var rule in legRules)
				for (var n = 0; n <= 20; n++)
				{
					var wps = Enumerable.Range(1, n).Select(i => C(i, (i * 7) % 5)).ToList();
					var thin = McvViaThin.Thin(wps, C(0, 0), C(n + 1, 0), rule);
					var ok = McvViaThin.TryPlanVia(wps, C(0, 0), C(n + 1, 0), rule, out var via);

					Assert.That(ok, Is.EqualTo(thin.Count <= BotMcvPlan.MaxPlanVia), $"n {n}");
					Assert.That(via.Length, Is.LessThanOrEqualTo(BotMcvPlan.MaxPlanVia), $"n {n}");
					Assert.That(via.ToArray(), Is.EqualTo(ok ? thin.ToArray() : Array.Empty<CPos>()), $"n {n}: the Via is the thinned list or nothing");

					// An ordered subsequence of the route: nothing invented, nothing reordered.
					var at = 0;
					foreach (var c in thin)
					{
						at = wps.IndexOf(c, at);
						Assert.That(at, Is.GreaterThanOrEqualTo(0), $"n {n}");
						at++;
					}
				}

			// The factory the answer uses accepts every Via the thinning lets through.
			Assert.That(BotMcvPlan.FieldSite(C(9, 9), Enumerable.Range(0, 8).Select(i => C(i, 0)).ToImmutableArray()).Via.Length, Is.EqualTo(8));
		}

		[Test]
		public void TheLegTestSeesZonesAndVisibleThreatsAlongTheLeg()
		{
			var zone = new[] { new McvThreatZone(C(10, 0), 2, -1) };
			Assert.That(McvSafePolicyCA.SegmentClear(C(0, 0), C(20, 0), zone, 0, null, 5), Is.False, "the leg crosses the zone");
			Assert.That(McvSafePolicyCA.SegmentClear(C(0, 5), C(20, 5), zone, 0, null, 5), Is.True, "it passes beside it");
			Assert.That(McvSafePolicyCA.SegmentClear(C(0, 0), C(20, 0), new[] { new McvThreatZone(C(10, 0), 2, 5) }, 10, null, 5), Is.True, "an expired zone");

			var threat = new[] { C(10, 4) };
			Assert.That(McvSafePolicyCA.SegmentClear(C(0, 0), C(20, 0), null, 0, threat, 5), Is.False, "a visible armed enemy within the abort distance of the leg");
			Assert.That(McvSafePolicyCA.SegmentClear(C(0, 0), C(20, 0), null, 0, threat, 3), Is.True, "farther than the abort distance");
			Assert.That(McvSafePolicyCA.SegmentClear(C(20, 7), C(0, 0), null, 0, null, 5), Is.True, "no zones, no threats, any direction");
			Assert.That(McvSafePolicyCA.SegmentClear(C(3, 3), C(3, 3), zone, 0, null, 5), Is.True, "a one-cell leg outside every zone");

			// The planner's leg test is this function over the request's zones and the visible threat cells, at the guard's abort distance.
			var issuer = Bots("ExpansionPlannerBotModule.McvIssuer.cs");
			Assert.That(issuer, Does.Contain("(a, b) => McvSafePolicyCA.SegmentClear(a, b, ctx.Zones, ctx.Now, threats, threatCells, passable), out via);"),
				"3b W1: the leg test also asks the MCV's locomotor (McvLadderTest pins McvLegPassable)");
			Assert.That(issuer, Does.Contain("var threatCells = ctx.P(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvAbortThreatCells));"));
			Assert.That(issuer, Does.Contain("|| player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy || !a.CanBeViewedByPlayer(player))"), "fog-honest");
		}

		// ---- P2 + M2: the revoke ------------------------------------------------------------------------------------------------------------------------

		[Test]
		public void RevokeIsTrueOnceThenFalseAndAnyReceiptClearsIt()
		{
			var book = new McvIssuerBook();
			Assert.That(book.TakeRevoke(7), Is.False, "never flagged");
			book.Flag(7);
			Assert.That(book.TakeRevoke(7), Is.True);
			Assert.That(book.TakeRevoke(7), Is.False, "true once");

			foreach (var outcome in Enum.GetValues<BotMcvPlanOutcome>())
			{
				book.Flag(7);
				book.Receipt(7, BotMcvPlan.FieldSite(C(1, 1)), outcome);
				Assert.That(book.Flagged(7), Is.False, outcome.ToString());
			}

			Assert.That(book.Receipt(7, BotMcvPlan.FieldSite(C(1, 1)), BotMcvPlanOutcome.Ordered), Is.False);
			Assert.That(book.Open(7)?.Cell, Is.EqualTo(C(1, 1)), "Ordered opens the plan");
			Assert.That(book.Receipt(7, BotMcvPlan.FieldSite(C(1, 1)), BotMcvPlanOutcome.Revoked), Is.False, "Revoked keeps the lease (C4: the manager's Stop drains under it)");
			Assert.That(book.Open(7), Is.Null, "every other outcome closes it");
			Assert.That(book.Receipt(7, default, BotMcvPlanOutcome.Abandoned), Is.False);
			Assert.That(book.Receipt(7, default, BotMcvPlanOutcome.Rejected), Is.False);
			Assert.That(book.Receipt(7, default, BotMcvPlanOutcome.Deployed), Is.True, "gone: the caller ends the lease and drops the entry");
			Assert.That(book.Receipt(8, default, BotMcvPlanOutcome.Lost), Is.True);
		}

		[Test]
		public void M2_TheSameNextAnswerIsNotARevoke()
		{
			var open = BotMcvPlan.FieldSite(C(40, 40), ImmutableArray.Create(C(10, 10)));
			Assert.That(McvIssuerLease.Differs(open, BotMcvPlan.FieldSite(C(40, 40))), Is.False, "the same site by another road is no reason to stop");
			Assert.That(McvIssuerLease.Differs(open, BotMcvPlan.FieldSite(C(40, 41))), Is.True, "another cell");
			Assert.That(McvIssuerLease.Differs(open, BotMcvPlan.DeployHere(C(40, 40))), Is.True, "another kind");
			Assert.That(McvIssuerLease.Differs(open, default), Is.True, "no plan");
			Assert.That(McvIssuerLease.Differs(null, BotMcvPlan.FieldSite(C(40, 40))), Is.True, "an unknown open plan counts as different");

			// The wiring: the flag is read once, the lease is taken before a true answer (C4), and the next answer is compared with the open plan.
			var revoked = Section(Bots("ExpansionPlannerBotModule.McvIssuer.cs"), "bool IBotMcvExpansionSiteProvider.McvPlanRevoked(Actor mcv)", "bool EnsureMcvLease(Actor mcv)");
			var take = revoked.IndexOf("!mcvIssuer.TakeRevoke(mcv.ActorID)", StringComparison.Ordinal);
			// MCV-LEASE-DEFER-01: a refused claim returns false before the armed answer (no ladder clock, no hand-out, no gate-refused Stop).
			var lease = revoked.IndexOf("if (!EnsureMcvLease(mcv))\n\t\t\t\treturn false;", StringComparison.Ordinal);
			var next = revoked.IndexOf("var next = McvArmedAnswer(mcv);", StringComparison.Ordinal);
			var differs = revoked.IndexOf("var revoke = McvIssuerLease.Differs(open, next);", StringComparison.Ordinal);
			Assert.That(take, Is.GreaterThan(0));
			Assert.That(lease, Is.GreaterThan(take));
			Assert.That(next, Is.GreaterThan(lease));
			Assert.That(differs, Is.GreaterThan(next));
			Assert.That(revoked, Does.Contain("return revoke;"));
		}

		[Test]
		public void TheAbortFlagsARevokeInsteadOfOrderingWhenArmed()
		{
			var safe = Bots("ExpansionPlannerBotModule.McvSafe.cs");
			var tick = Section(safe, "void McvSafeTick(IBot bot)", "bool McvSafeAbortHome(");
			Assert.That(tick, Does.Contain("if (McvSingleIssuerArmed)\n\t\t\t\t\tmcvIssuer.Flag(mcv.ActorID);\n\t\t\t\telse if (!McvSafeAbortHome(bot, policy, zones, now, mcv))\n\t\t\t\t\tbot.QueueOrder(new Order(\"Stop\", mcv, false));"));
			Assert.That(Count(safe, "McvSafeAbortHome(bot,"), Is.EqualTo(1), "the move home has one caller, the off branch");
			Assert.That(Count(Bots("ExpansionPlannerBotModule.McvIssuer.cs"), "mcvIssuer.Flag("), Is.Zero, "the abort is the only revoke source in 3a");
		}

		// ---- P1: no planner order on an MCV while armed (source pins) -----------------------------------------------------------------------------------

		[Test]
		public void NoPlannerOrderReachesAnMcvWhileArmed()
		{
			var dir = Path.Combine(AppContext.BaseDirectory, "source", "mods", "Cameo", "Traits", "BotModules");
			var hits = Directory.GetFiles(dir, "ExpansionPlannerBotModule*.cs")
				.Select(f => (Name: Path.GetFileName(f), N: Count(File.ReadAllText(f), "QueueOrder(")))
				.Where(h => h.N > 0)
				.OrderBy(h => h.Name, StringComparer.Ordinal)
				.ToArray();
			Assert.That(hits, Is.EqualTo(new[] { ("ExpansionPlannerBotModule.Evacuation.cs", 1), ("ExpansionPlannerBotModule.McvSafe.cs", 4), ("ExpansionPlannerBotModule.SlaveMinerField01.cs", 1) }),
				"the four MCV orders of MCV-SAFE, the one yard order of EXP-EVAC-01 and the one pack-up order of SLAVE-MINER-FIELD-01, no other");

			// EXP-EVAC-01 orders an own construction yard, never an MCV: the guard stands before the one order.
			var evacuation = Bots("ExpansionPlannerBotModule.Evacuation.cs");
			var yardOnly = evacuation.IndexOf("|| BotUnitLeases.Of(player).IsMcvType(yard.Info))\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			Assert.That(yardOnly, Is.GreaterThan(0), "an MCV is skipped");
			Assert.That(evacuation.IndexOf("bot.QueueOrder(new Order(\"Move\", yard, ", StringComparison.Ordinal), Is.GreaterThan(yardOnly), "the order goes to the yard, behind the guard");

			// SLAVE-MINER-FIELD-01 packs up an own deployed ore refinery. The actor it orders is a building: an MCV or a miner on wheels never passes the guard.
			var minerTick = Section(Bots("ExpansionPlannerBotModule.SlaveMinerField01.cs"), "void SlaveMinerTick(IBot bot)", "bool MinerFieldWaits(");
			var buildingOnly = minerTick.IndexOf("miner.Info.TraitInfos<BuildingInfo>().FirstOrDefault() is not { } here)\n\t\t\t\t\tcontinue;", StringComparison.Ordinal);
			Assert.That(buildingOnly, Is.GreaterThan(0), "only a building is packed up");
			Assert.That(minerTick.IndexOf("bot.QueueOrder(new Order(\"DeployTransform\", miner, false));", StringComparison.Ordinal), Is.GreaterThan(buildingOnly), "the order goes to that building, behind the guard");

			var safe = Bots("ExpansionPlannerBotModule.McvSafe.cs");
			var issue = Section(safe, "void McvSafeIssue(Actor mcv", "CPos? McvSafeFallback(");
			Assert.That(issue, Does.Contain("if (!McvSingleIssuerArmed)\n\t\t\t{\n\t\t\t\tvar queued = false;\n\t\t\t\tforeach (var wp in waypoints)\n\t\t\t\t{\n\t\t\t\t\tmcvSafeBot.QueueOrder("));
			Assert.That(issue.IndexOf("RecordMcvRouteStart(", StringComparison.Ordinal), Is.GreaterThan(issue.IndexOf("if (!McvSingleIssuerArmed)", StringComparison.Ordinal)), "the bookkeeping stays");

			// The move home (two orders) is reached only through the off branch pinned above; the Stop is that branch's fallback.
			var fallback = Section(safe, "CPos? McvSafeFallback(McvSafeContext ctx, Actor mcv)", "int McvNearestVisibleThreatCells(");
			Assert.That(fallback, Does.StartWith("CPos? McvSafeFallback(McvSafeContext ctx, Actor mcv)\n\t\t{\n\t\t\t// M2-d P2"));
			Assert.That(fallback, Does.Contain("if (McvSingleIssuerArmed)\n\t\t\t\treturn null;\n\n\t\t\tif (ctx.P("), "no base deploy while armed: the first statement");

			var issuer = Bots("ExpansionPlannerBotModule.McvIssuer.cs");
			Assert.That(issuer, Does.Not.Contain("QueueOrder").And.Not.Contain("new Order("));
			Assert.That(Bots("McvIssuerLease.cs"), Does.Not.Contain("QueueOrder").And.Not.Contain("new Order("));
			Assert.That(Bots("McvViaThin.cs"), Does.Not.Contain("QueueOrder").And.Not.Contain("new Order("));
		}

		[Test]
		public void TheOffAnswerIsTheDefaultAdapterAndTheArmedAnswerTakesTheLeaseFirst()
		{
			var issuer = Bots("ExpansionPlannerBotModule.McvIssuer.cs");
			var plan = Section(issuer, "BotMcvPlan IBotMcvExpansionSiteProvider.McvExpansionPlan(Actor mcv)", "BotMcvPlan McvArmedAnswer(Actor mcv)");
			Assert.That(plan, Does.Contain("if (IsTraitDisabled || !McvSingleIssuerArmed)\n\t\t\t{\n\t\t\t\tvar s = ((IBotMcvExpansionSiteProvider)this).McvExpansionSite(mcv);\n"
				+ "\t\t\t\treturn s.HasValue ? BotMcvPlan.FieldSite(s.Value) : default;\n\t\t\t}\n\n"),
				"off: the engine's default adapter, byte for byte");
			// MCV-LEASE-DEFER-01: on, EnsureMcvLease is the first statement, and a refused claim answers the engine's silent Deferred before the armed answer runs.
			Assert.That(plan, Does.Contain("\t\t\tif (!EnsureMcvLease(mcv))\n\t\t\t\treturn BotMcvPlan.Deferred();\n\n\t\t\treturn McvArmedAnswer(mcv);"),
				"a refused lease plans nothing: no order, no receipt, no ladder clock");
			var ensure = Section(issuer, "bool EnsureMcvLease(Actor mcv)", "void EndMcvIssuerLease(uint id, Actor mcv = null)");
			Assert.That(Count(ensure, "return true;"), Is.EqualTo(2), "a yard, a dead actor or no registry has nothing to hold");
			Assert.That(ensure, Does.Contain("mcvIssuer.Hold(id, held ? token : 0);\n\t\t\treturn held;"), "false only for a refused claim, after the token-0 entry is kept for the sweep");
			Assert.That(issuer, Does.Contain("bool McvSingleIssuerArmed => BotUnitLeases.Of(player)?.McvSingleIssuerOn == true;"), "resolved at every use, never cached");

			// The capture flag is set only around the site core of the armed answer.
			Assert.That(Count(issuer, "mcvPlanCapture = mcv;"), Is.EqualTo(1));
			var armed = Section(issuer, "BotMcvPlan McvArmedAnswer(Actor mcv)", "BotMcvPlan McvNoSiteAnswer(Actor mcv)");
			Assert.That(armed, Does.Contain("mcvPlanCapture = mcv;\n\t\t\tvar site = ((IBotMcvExpansionSiteProvider)this).McvExpansionSite(mcv);\n\t\t\tmcvPlanCapture = outer;"));
			// M2-d 3b: no site goes to the ladder; rung 1 voids an older rung-4 search before it answers FieldSite(site, Via).
			Assert.That(armed, Does.Contain("if (!site.HasValue)\n\t\t\t{\n\t\t\t\tif (WantsMcvGrace(mcv))\n\t\t\t\t\treturn default;\n\n\t\t\t\treturn McvNoSiteAnswer(mcv);\n\t\t\t}\n\n\t\t\t// Rung 1, the planned site: a rung-4 search from an older position is void.\n"
				+ "\t\t\tMcvLadderSiteFound(id);\n\t\t\treturn BotMcvPlan.FieldSite(site.Value, mcvIssuer.Via(id));"), "no site goes to the ladder");
			Assert.That(issuer, Does.Contain("BotMcvPlan McvNoSiteAnswer(Actor mcv) => McvLadderAnswer(mcv);"), "3b: the never-wander ladder replaced the 3a NoOpinion seam");

			// The Via is stored only for the captured MCV, after McvSafeIssue.
			var site = Section(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), "CPos? IBotMcvExpansionSiteProvider.McvExpansionSite(Actor mcv)", "bool ScalingDeployCellExists(");
			Assert.That(site, Does.Contain("var capture = mcvPlanCapture == mcv;"));
			Assert.That(site.IndexOf("if (capture)\n\t\t\t\t\tmcvIssuer.SetVia(mcv.ActorID, planVia);", StringComparison.Ordinal), Is.GreaterThan(site.IndexOf("McvSafeIssue(mcv, s.Index, safeRoute);", StringComparison.Ordinal)));

			// A yard (no Mobile) gets NoOpinion: the site core returns null for it, and the lease and the receipts skip it.
			Assert.That(site, Does.Contain("if (IsTraitDisabled || mcv == null || !mcv.Info.HasTraitInfo<MobileInfo>())\n\t\t\t\treturn null;"));
			Assert.That(issuer, Does.Contain("if (mcv == null || mcv.IsDead || !mcv.Info.HasTraitInfo<MobileInfo>())\n\t\t\t\treturn true;"));
			Assert.That(issuer, Does.Contain("if (mcv == null || !mcv.Info.HasTraitInfo<MobileInfo>() || !McvSingleIssuerArmed)\n\t\t\t\treturn;"));
		}

		// ---- C1: the book and the lease never drift -----------------------------------------------------------------------------------------------------

		[Test]
		public void C1_ABookReleaseEndsTheRegistryLeaseInTheSameCall()
		{
			foreach (var on in new[] { false, true })
			{
				var l = new Leases { On = on, Tick = 100 };
				var issuer = new McvIssuerBook();
				var book = new McvLeaseBook();

				// The armed ask: the lease, then the field.
				Assert.That(ExpansionMcvLease.Acquire(l, null, 100, issuer.Token(1), out var token), Is.True);
				issuer.Hold(1, token);
				book.Grant(1, 3, C(40, 40), C(5, 5), 100);

				// A book release (P8 stall, an invalidated site, an abort, a gone holder) runs ReleaseMcvLease: the book, then the lease by its token.
				l.Tick = 150;
				Assert.That(book.Release(1), Is.True);
				Assert.That(ExpansionMcvLease.Part(l, null, issuer.ForgetToken(1), McvIssuerLease.PartingTicks), Is.True);
				Assert.That(issuer.Token(1), Is.Zero, "the planner holds no token any more");
				var parted = l.LeaseOf(null).Value;
				Assert.That((parted.Token, parted.ExpiresTick), Is.EqualTo((token, 150 + McvIssuerLease.PartingTicks)), $"on {on}: cut to the parting length in the same call");
				l.Tick = 150 + McvIssuerLease.PartingTicks;
				Assert.That(l.LeaseOf(null), Is.Null, "and over once the last order could drain");
			}

			// Restore without the unit: the load puts the saved lease in the book; the planner holds no token (tokens are not saved), so the holder-gone
			// release ends nothing in the registry (the registry drops a gone unit's lease itself).
			{
				var l = new Leases { Tick = 10 };
				var issuer = new McvIssuerBook();
				var book = new McvLeaseBook();
				ExpansionPlannerBotModule.McvLeaseSave.Restore(new[] { new ExpansionPlannerBotModule.SavedLease(1, 40, 40) }, book, true, 10, _ => false, null);
				Assert.That(book.Holds(1), Is.True);
				Assert.That(book.Release(1), Is.True);
				Assert.That(ExpansionMcvLease.Part(l, null, issuer.ForgetToken(1), McvIssuerLease.PartingTicks), Is.False, "no token, nothing to end");
			}

			// The wiring: ReleaseMcvLease is the one release path of the book (pinned in ExpandFix01Test), and it ends the lease right after the book.
			var fix = Bots("ExpansionPlannerBotModule.ExpandFix.cs");
			var release = Section(fix, "void ReleaseMcvLease(uint actorId)", "void ReleaseTeamClaimOnAbort(uint actorId)");
			Assert.That(release.IndexOf("EndMcvIssuerLease(actorId);", StringComparison.Ordinal), Is.GreaterThan(release.IndexOf("mcvLeases.Release(actorId);", StringComparison.Ordinal)));
			Assert.That(release, Does.Contain("if (mcvIssuer.Count > 0 && mcvPlanCapture?.ActorID != actorId)"), "off: no entry, nothing runs; inside the MCV's own ask the ask holds the lease");
			var end = Section(Bots("ExpansionPlannerBotModule.McvIssuer.cs"), "void EndMcvIssuerLease(uint id, Actor mcv = null)", "void McvIssuerSweep()");
			Assert.That(end, Does.Contain("var token = mcvIssuer.ForgetToken(id);"));
			Assert.That(end, Does.Contain("ExpansionMcvLease.Part(BotUnitLeases.Of(player), mcv, token, McvIssuerLease.PartingTicks);"));
		}

		[Test]
		public void C1_ALostLeaseEndsTheBookEntry()
		{
			var issuerOwner = ExpansionMcvLease.IssuerOwner;
			Assert.That(McvIssuerLease.Lost(null), Is.False, "expired or none: the manager asks only idle MCVs, so a lease lapses on a long drive");
			Assert.That(McvIssuerLease.Lost(new BotLease(issuerOwner, BotLeasePurpose.McvExpansion, 0, 100, 9)), Is.False, "the issuer's own lease, any token");
			Assert.That(McvIssuerLease.Lost(new BotLease("SquadManagerBotModuleCA", BotLeasePurpose.Emergency, 0, 100, 9)), Is.True, "an emergency took it");
			Assert.That(McvIssuerLease.Lost(new BotLease("UnitRepairBotModule", BotLeasePurpose.McvExpansion, 0, 100, 9)), Is.True, "another owner");
			Assert.That(McvIssuerLease.Lost(new BotLease(issuerOwner, BotLeasePurpose.Squad, 0, 100, 9)), Is.True, "another purpose");

			// A preempt takes the leased MCV: the sweep sees the loss and ends the field reservation.
			var l = new Leases { Tick = 0 };
			var issuer = new McvIssuerBook();
			var book = new McvLeaseBook();
			ExpansionMcvLease.Acquire(l, null, 100, 0, out var token);
			issuer.Hold(1, token);
			book.Grant(1, 3, C(40, 40), C(5, 5), 0);
			l.Tick = 10;
			l.Table.Preempt(1, "SquadManagerBotModuleCA", BotLeasePurpose.Emergency, l.Tick, 500);
			Assert.That(McvIssuerLease.Lost(l.LeaseOf(null)), Is.True);
			issuer.ForgetToken(1);
			Assert.That(book.Release(1), Is.True);
			Assert.That(ExpansionMcvLease.Part(l, null, issuer.ForgetToken(1), McvIssuerLease.PartingTicks), Is.False, "the lease is not ours: nothing is cut");
			Assert.That(l.LeaseOf(null).Value.Owner, Is.EqualTo("SquadManagerBotModuleCA"));

			// The wiring: the sweep (every planner tick, armed only) releases the book through ReleaseMcvLease; a dead MCV's state ends there too and its book
			// entry in the replan's holder-gone sweep (pinned in McvLeaseBookTest), which also hands the field to a new yard.
			var issuerSrc = Bots("ExpansionPlannerBotModule.McvIssuer.cs");
			var sweep = Section(issuerSrc, "void McvIssuerSweep()", "int McvIssuerLeaseTicks()");
			Assert.That(sweep, Does.Contain("if (mcvIssuer.Count == 0)\n\t\t\t\treturn;"), "nothing while the switch is off");
			Assert.That(sweep, Does.Contain("if (mcv == null || mcv.IsDead || mcv.Owner != player)\n\t\t\t\t{\n\t\t\t\t\tif (mcvGrace?.Remove(id) == true)\n\t\t\t\t\t\tmcvPending.Remove(id);\n\n\t\t\t\t\tEndMcvIssuerLease(id, mcv);\n\t\t\t\t\tmcvIssuer.Drop(id);\n\t\t\t\t\tcontinue;\n\t\t\t\t}"));
			Assert.That(sweep, Does.Contain("if (!McvIssuerLease.Lost(leases?.LeaseOf(mcv)))\n\t\t\t\t\tcontinue;"));
			Assert.That(sweep, Does.Contain("LeaseObserved((int)McvLeaseEnd.LeaseLost, id, mcvLeases.FieldOf(id), default);\n\t\t\t\t\tReleaseMcvLease(id);"));
			Assert.That(Count(issuerSrc, "ReleaseMcvLease("), Is.EqualTo(1), "the fifth book release site (the four others: invalidation, abort, holder gone, stall)");
			Assert.That(Section(Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs"), "void BotTickVisit(IBot bot)", "void Replan(IBot bot)"),
				Does.Contain("McvSafeTick(bot);\n\n\t\t\t// M2-d M1/C1: the armed planner's per-MCV state follows the MCVs and their leases (nothing while the switch is off).\n\t\t\tMcvIssuerSweep();"));
		}

		[Test]
		public void C1_AfterALoadTheFirstArmedAskTakesTheLeaseBackAndTheSaveFormatIsUnchanged()
		{
			// The registry brought the MCV's lease back (RestoredPurposes McvExpansion); the planner's book of tokens is empty after the load.
			foreach (var on in new[] { false, true })
			{
				var l = new Leases { On = on, Tick = 500 };
				Assert.That(l.TryClaim(null, ExpansionMcvLease.IssuerOwner, BotLeasePurpose.McvExpansion, 100, out var restored), Is.True);
				var issuer = new McvIssuerBook();
				Assert.That(ExpansionMcvLease.Acquire(l, null, McvIssuerLease.Ticks(25, 40), issuer.Token(1), out var token), Is.True);
				Assert.That(token, Is.EqualTo(restored), $"on {on}: the same lease, renewed");
				issuer.Hold(1, token);
				Assert.That(issuer.Token(1), Is.EqualTo(restored));
			}

			Assert.That(ExpansionPlannerBotModule.McvLeaseSave.Key, Is.EqualTo("McvLeasesV1"), "the save format is unchanged");
			foreach (var file in new[] { "ExpansionPlannerBotModule.McvIssuer.cs", "McvIssuerLease.cs", "McvViaThin.cs" })
				Assert.That(Bots(file), Does.Not.Contain("IGameSaveTraitData").And.Not.Contain("McvLeaseSave").And.Not.Contain("MiniYaml"), file + ": nothing new is saved");
		}

		// ---- C3: the gate judges at drain time ------------------------------------------------------------------------------------------------------

		[Test]
		public void C3_TheLeaseOutlivesTheManagersLargestScanPlusTheDrain()
		{
			// The manager's own scan interval, from the shipped yaml (the default when the yaml leaves it out).
			var nodes = MiniYaml.FromString(Source("packaging/ai.yaml"), "ai").Single(n => n.Key == "Player").Value.Nodes;
			var manager = FieldLoader.Load<McvExpansionManagerBotModuleInfo>(nodes.Single(n => n.Key == "McvExpansionManagerBotModule").Value);
			var scan = manager.ScanForNewMcvInterval;
			Assert.That(scan, Is.GreaterThan(0));

			// The first scan is drawn from [scan, 2 x scan); after that every scan. The drain adds up to 24 ticks.
			var largest = McvIssuerLease.LargestScanTicks(scan);
			Assert.That(largest, Is.GreaterThanOrEqualTo(2 * scan - 1));
			for (var guard = 5; guard <= 200; guard++) // AggTeamMcvGuardIntervalTicks: Range 5-200
				Assert.That(McvIssuerLease.Ticks(guard, largest), Is.GreaterThanOrEqualTo(largest + 25), $"guard {guard}");
			Assert.That(McvIssuerLease.Ticks(0, largest), Is.EqualTo(largest + McvIssuerLease.DrainSlackTicks), "MCV-SAFE off: the floor");

			// At the shipped defaults the plan's 4 x AggTeamMcvGuardIntervalTicks already clears the floor.
			var guardDefault = new SquadManagerBotModuleCAInfo().AggTeamMcvGuardIntervalTicks;
			Assert.That(McvIssuerLease.Ticks(guardDefault, largest), Is.EqualTo(4 * guardDefault));
			Assert.That(McvIssuerLease.DrainSlackTicks, Is.GreaterThanOrEqualTo(25));

			// The planner reads both inputs at run time: the guard interval through the layered resolver, the scan interval from the managers' Info.
			var ticks = Section(Bots("ExpansionPlannerBotModule.McvIssuer.cs"), "int McvIssuerLeaseTicks()", "bool McvPlanVia(");
			Assert.That(ticks, Does.Contain("policy?.McvSafeParam(nameof(SquadManagerBotModuleCAInfo.AggTeamMcvGuardIntervalTicks)) ?? 0;"));
			Assert.That(ticks, Does.Contain("scan = Math.Max(scan, manager.Info.ScanForNewMcvInterval);"));
			Assert.That(ticks, Does.Contain("return McvIssuerLease.Ticks(guard, Math.Max(0, mcvLargestScanTicks));"));
			Assert.That(Bots("ExpansionPlannerBotModule.McvIssuer.cs"), Does.Contain("ExpansionMcvLease.Acquire(leases, mcv, McvIssuerLeaseTicks(), mcvIssuer.Token(id), out var token);"));
		}

		[Test]
		public void C3_AManagerOrderOnTheLeasedMcvIsAllowedAndNotStaleAfterARenewal()
		{
			foreach (var on in new[] { false, true })
			{
				var ticks = McvIssuerLease.Ticks(25, McvIssuerLease.LargestScanTicks(20));
				var l = new Leases { On = on, Tick = 1000 };

				// The ask: EnsureMcvLease takes the lease; the manager queues its orders right after, stamped with this lease.
				Assert.That(ExpansionMcvLease.Acquire(l, null, ticks, 0, out var token), Is.True);
				var lease = l.LeaseOf(null).Value;
				Assert.That(BotIssuer.TypeOf(Manager), Is.EqualTo(lease.Owner), "issuer type = lease owner type");
				Assert.That(BotOrderStale.Captures(Manager, lease), Is.True);
				var stamp = BotOrderStale.Stamp(lease);

				// The next ask renews it before the order drains (a scan later); the order drains 24 ticks after it was queued.
				l.Tick = 1020;
				Assert.That(ExpansionMcvLease.Acquire(l, null, ticks, token, out var again), Is.True);
				Assert.That(again, Is.EqualTo(token), $"on {on}: a renewal keeps the token");
				Assert.That(l.Renews, Is.EqualTo(on ? 1 : 0), "the exact renewal with the mission row on");

				l.Tick = 1020 + 24;
				var atDrain = l.LeaseOf(null);
				Assert.That(atDrain, Is.Not.Null, "alive at drain time");
				Assert.That(BotOrderStale.IsStale(Manager, atDrain, stamp), Is.False, "not dropped by the stale guard");
				Assert.That(BotOrderGate<int>.Decide(Manager, atDrain.Value.Owner, true, false, Emergency, true), Is.EqualTo(BotOrderVerdict.Allow), "Allow, even enforcing and strict");
				Assert.That(new BotOrderGate<int>().Judge(Manager, atDrain.Value.Owner, true, false, Emergency, true, true, true).Verdict, Is.EqualTo(BotOrderVerdict.Allow), "and with the MCV rule armed");

				// Without a renewal the first order still drains under the first lease.
				var fresh = new Leases { On = on, Tick = 0 };
				ExpansionMcvLease.Acquire(fresh, null, ticks, 0, out _);
				fresh.Tick = McvIssuerLease.LargestScanTicks(20) - 1 + 24;
				Assert.That(fresh.LeaseOf(null), Is.Not.Null, "the largest scan gap plus the drain");
			}
		}

		// ---- C4: the parting lease -----------------------------------------------------------------------------------------------------------------

		[Test]
		public void C4_APartingLeaseKeepsTheTokenForTheLastOrderAndThenExpires()
		{
			foreach (var on in new[] { false, true })
			{
				var l = new Leases { On = on, Tick = 0 };
				ExpansionMcvLease.Acquire(l, null, 100, 0, out var token);
				var stamp = BotOrderStale.Stamp(l.LeaseOf(null).Value); // the last order, queued just before the end

				l.Tick = 50;
				Assert.That(ExpansionMcvLease.Part(l, null, token + 1, McvIssuerLease.PartingTicks), Is.False, "another token: nothing");
				Assert.That(ExpansionMcvLease.Part(l, null, 0, McvIssuerLease.PartingTicks), Is.False, "no token: nothing");
				Assert.That(l.LeaseOf(null).Value.ExpiresTick, Is.EqualTo(100), "untouched");

				Assert.That(ExpansionMcvLease.Part(l, null, token, McvIssuerLease.PartingTicks), Is.True);
				l.Tick = 50 + 24;
				Assert.That(l.LeaseOf(null), Is.Not.Null, $"on {on}: the last order drains while the MCV is held");
				Assert.That(BotOrderStale.IsStale(Manager, l.LeaseOf(null), stamp), Is.False, "same token and revision");
				l.Tick = 50 + McvIssuerLease.PartingTicks;
				Assert.That(l.LeaseOf(null), Is.Null, "then it expires by itself");
			}

			// Another owner's lease is never cut.
			var other = new Leases();
			other.TryClaim(null, nameof(BaseBuilderBotModuleCA), BotLeasePurpose.McvExpansion, 100, out var demand);
			Assert.That(ExpansionMcvLease.Part(other, null, demand, McvIssuerLease.PartingTicks), Is.False, "the demand owner's lease");
			Assert.That(other.LeaseOf(null).Value.ExpiresTick, Is.EqualTo(100));
			Assert.That(McvIssuerLease.PartingTicks, Is.GreaterThanOrEqualTo(25), "the Engineer precedent: longer than the 24-tick worst drain");

			// The wiring: the Deployed/Lost receipt parts the lease and drops the state; Revoked keeps the lease (pinned in the book test above).
			var receipt = Section(Bots("ExpansionPlannerBotModule.McvIssuer.cs"), "void IBotMcvExpansionSiteProvider.McvPlanReceipt(", "bool IBotMcvExpansionSiteProvider.McvPlanRevoked(");
			Assert.That(receipt, Does.Contain("if (!mcvIssuer.Receipt(id, plan, outcome))\n\t\t\t\treturn;"));
			Assert.That(receipt.IndexOf("mcvIssuer.Drop(id);", StringComparison.Ordinal), Is.GreaterThan(receipt.IndexOf("EndMcvIssuerLease(id, mcv);", StringComparison.Ordinal)));
		}

		// ---- M1: the state follows the MCV, not the receipt ---------------------------------------------------------------------------------------

		[Test]
		public void M1_AGoneMcvLosesItsStateWhateverTheLastReceiptSaid()
		{
			// A yard after Revoked: the last receipt closed the plan, no Deployed follows. The sweep drops the entry once the MCV is gone.
			var book = new McvIssuerBook();
			book.Hold(4, 77);
			book.Receipt(4, BotMcvPlan.FieldSite(C(9, 9)), BotMcvPlanOutcome.Ordered);
			book.SetVia(4, ImmutableArray.Create(C(3, 3)));
			book.Receipt(4, BotMcvPlan.FieldSite(C(9, 9)), BotMcvPlanOutcome.Revoked);
			Assert.That(book.Token(4), Is.EqualTo(77), "Revoked keeps the lease");
			Assert.That(book.ForgetToken(4), Is.EqualTo(77), "the sweep ends it");
			book.Drop(4);
			Assert.That(book.Has(4), Is.False);
			Assert.That(book.Via(4), Is.Empty);
			Assert.That(book.Open(4), Is.Null);
			Assert.That(book.Count, Is.Zero);

			var ids = new List<uint> { 99 };
			book.Hold(5, 1);
			book.Hold(6, 2);
			book.CopyIds(ids);
			Assert.That(ids, Is.EquivalentTo(new uint[] { 5, 6 }), "a fresh list of the entries, the old content dropped");
		}
	}
}
