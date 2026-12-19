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
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// LEASE-CLAIM-SWEEP-01 (Orchestrator task; design pending/LEASE_CLAIM_SWEEP_01_DESIGN_FABLE_01.md): a counting or logging read of the idle pool must not take an Idle
	// lease, because a DEV log row would then change lease state that a release game does not. The take sites keep TeamLeadJoinable. The squad manager needs a World, so
	// the no-claim proof is a text proof plus the pure rule; say so in the gate report: pins, not a run of the mod.
	[TestFixture]
	public sealed class LeaseClaimSweep01Test
	{
		const string Bots = "mods/CA/Traits/BotModules/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Body(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a + from.Length, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text[a..b];
		}

		static int Count(string text, string needle) => Regex.Matches(text, Regex.Escape(needle)).Count;

		[Test]
		public void ReadRuleAnswersAsTheClaimingCheckWithoutClaiming()
		{
			Assert.That(TeamLeadJoinReadRule.PoolOk(false, false), Is.True, "pool off, free unit: the old predicate had no lease check");
			Assert.That(TeamLeadJoinReadRule.PoolOk(false, true), Is.True, "pool off, held by another: the old predicate had no lease check either");
			Assert.That(TeamLeadJoinReadRule.PoolOk(true, false), Is.True, "pool on, free unit: the claim would succeed");
			Assert.That(TeamLeadJoinReadRule.PoolOk(true, true), Is.False, "pool on, another owner holds the unit");
		}

		[Test]
		public void ReadPredicateHasNoClaimPath()
		{
			var teamLead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var read = Body(teamLead, "bool TeamLeadJoinableRead(", "// This seat's Rush squad");
			Assert.That(read, Does.Not.Contain("TryClaim"), "a read must never claim");
			Assert.That(read, Does.Not.Contain("AdoptIdle"), "a read must never adopt an Idle lease");
			Assert.That(read, Does.Not.Contain("PoolLeaseOk"), "PoolLeaseOk claims as a side effect");
			Assert.That(read, Does.Contain("BotUnitLeases.IsClaimedByOther(leases, u.Actor, LeaseOwner)"));
		}

		[Test]
		public void TeamLeadCountingReadsUseTheReadPredicate()
		{
			var teamLead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			Assert.That(Count(teamLead, "TeamLeadJoinableRead"), Is.EqualTo(6), "the definition, TeamLeadPoolValue, TeamLeadBlob, the two TeamLeadPrepare floors, and the merge filter");
			Assert.That(Count(teamLead, "TeamLeadJoinable(u)"), Is.EqualTo(1), "the only claiming call left in this file is the merge take, inside its loop");
			Assert.That(Body(teamLead, "long TeamLeadPoolValue()", "/// <summary>"), Does.Contain("if (!TeamLeadBarJoinableOn || TeamLeadJoinableRead(u))"));
			Assert.That(Body(teamLead, "(int Units, long Value) TeamLeadBlob()", "foreach (var s in Squads)"), Does.Contain("Count(TeamLeadJoinableRead)"));
		}

		// A not-ready batch leaves zero new claims: the merge filters with the read, runs the batch check, and claims only inside its take loop.
		[Test]
		public void MergeClaimsOnlyWhatItTakesAndNotAReadyBatchClaimsNothing()
		{
			var teamLead = Source(Bots + "SquadManagerBotModuleCA.TeamLead.cs");
			var merge = Body(teamLead, "bool TeamLeadMergeIntoGatherSquad(", "// A team Rush squad: not the stalemate breaker");
			Assert.That(merge, Does.Contain("unitsHangingAroundTheBase.Where(u => TeamLeadJoinableRead(u)"), "the filter reads, it does not claim");
			var batch = merge.IndexOf("BatchReady(joinable.Count", StringComparison.Ordinal);
			var loop = merge.IndexOf("foreach (var u in joinable)", StringComparison.Ordinal);
			var claim = merge.IndexOf("TeamLeadJoinable(u)", StringComparison.Ordinal);
			Assert.That(batch, Is.GreaterThan(0));
			Assert.That(merge.IndexOf("return false;", batch, StringComparison.Ordinal), Is.LessThan(loop), "a not-ready batch returns before the loop");
			Assert.That(claim, Is.GreaterThan(loop), "the only claim is inside the take loop");
			Assert.That(merge.IndexOf("TeamLeadJoinable(", StringComparison.Ordinal), Is.EqualTo(claim), "no claim call precedes the loop");
			Assert.That(merge, Does.Contain("LedgerClaim(joinDuty, nameof(TeamLeadMergeIntoGatherSquad), \"gather_merge_seq\" + order.Seq, taken);"), "ledger only the taken units");
			Assert.That(merge, Does.Contain("DutyMapClaim(joinDuty, order.Seq, false, taken);"));
		}

		[Test]
		public void LatePushCountsUseTheReadPredicateAndTheTakeKeepsTheClaim()
		{
			var latePushP2 = Source(Bots + "SquadManagerBotModuleCA.LatePushP2.cs");
			Assert.That(Count(latePushP2, "TeamLeadJoinableRead"), Is.EqualTo(2), "reinforce count and handover count");
			Assert.That(latePushP2, Does.Contain("if (keep.Count < send && (only == null || only.Contains(u.Actor.ActorID)) && TeamLeadJoinable(u))"),
				"the take tests the unit set first, so a unit outside it is never claimed");
		}

		[Test]
		public void OtherCountOnlyPoolReadsUseTheReadPredicate()
		{
			var pipeline = Source(Bots + "SquadManagerBotModuleCA.Pipeline02.cs");
			Assert.That(pipeline, Does.Contain("if (unitsHangingAroundTheBase.Count(TeamLeadJoinableRead) < min)"), "ArmyMayJoin counts only");
			var v07 = Source(Bots + "SquadManagerBotModuleCA.V07.cs");
			Assert.That(v07, Does.Contain("if (!TeamLeadJoinableRead(u))"), "TeamLeadAllInRejoinGroup counts only");
			var bars = Source(Bots + "SquadManagerBotModuleCA.LatePushBars.cs");
			Assert.That(bars, Does.Contain("if (TeamLeadJoinableRead(u))"), "LatePushFreeUnits counts only");
		}

		[Test]
		public void DescribeMethodsInTheLogPartialsNeverClaim()
		{
			var dir = Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules");
			var files = Directory.GetFiles(dir, "SquadManagerBotModuleCA*Log*.cs");
			Assert.That(files.Length, Is.GreaterThanOrEqualTo(3), "the decision-log partials are there");

			var describes = 0;
			foreach (var f in files)
			{
				var text = File.ReadAllText(f).Replace("\r\n", "\n");
				foreach (Match m in Regex.Matches(text, @"\bvoid Describe\w*\("))
				{
					describes++;

					// A method body is every line indented deeper than the two-tab member level; the next member header or closing brace at that level ends it.
					var rest = text.Substring(m.Index + 1);
					var end = Regex.Match(rest, @"\n\t\t[^\t\n]");
					var body = end.Success ? rest.Substring(0, end.Index) : rest;

					Assert.That(body, Does.Not.Contain("TeamLeadJoinable("), f + ": " + m.Value);
					Assert.That(body, Does.Not.Contain("PoolLeaseOk"), f + ": " + m.Value);
					Assert.That(body, Does.Not.Contain("TryClaim"), f + ": " + m.Value);
					Assert.That(body, Does.Not.Contain("AdoptIdle"), f + ": " + m.Value);
				}
			}

			Assert.That(describes, Is.GreaterThanOrEqualTo(1), "DescribeWaveMinState is one of them");
		}
	}
}
