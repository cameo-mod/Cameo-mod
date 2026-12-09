#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// MCV decision rows (mcv topic, MCV-DEPLOY-FAIL-01 logging): every new row sits behind the existing decision-log switch, the hand-out row is change-only,
	// and the position sample is every McvSampleIntervalTicks. Source pins only: the rows read the world and write to the sink, nothing else.
	[TestFixture]
	public sealed class McvDecisionLogTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Log() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.DecisionLog.cs");

		static string Safe() => Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.McvSafe.cs");

		static readonly string[] Rows = { "RecordMcvHandout", "RecordMcvRouteStart", "RecordMcvDeployFailed", "RecordMcvBreaker", "RecordMcvPositionSample", "RecordMcvProduced" };

		[Test]
		public void EveryRowIsGatedOnTheExistingDecisionSwitchBeforeItsFirstCommit()
		{
			var log = Log();
			foreach (var row in Rows)
			{
				var at = log.IndexOf("void " + row + "(", StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThanOrEqualTo(0), row + " is defined");
				var end = log.IndexOf("\n\t\t}", at, StringComparison.Ordinal);
				Assert.That(end, Is.GreaterThan(at), row + " has a closing brace");
				var body = log.Substring(at, end - at);
				var gate = body.IndexOf("decisionHub?.Decisions.Enabled != true", StringComparison.Ordinal);
				Assert.That(gate, Is.GreaterThanOrEqualTo(0), row + " is gated on the decision switch");
				Assert.That(gate, Is.LessThan(body.IndexOf("Commit(", StringComparison.Ordinal)), row + " gates before it commits");
			}
		}

		[Test]
		public void TheSampleIsEveryThreeHundredTicksAndSampledFromTheGuardPass()
		{
			Assert.That(Log(), Does.Contain("public const int McvSampleIntervalTicks = 300;"), "sample interval");
			Assert.That(Safe(), Does.Contain("RecordMcvPositionSample(mcv, track, now);"), "sampled in the guard loop, before the idle branch");
			var guardLoop = Safe().IndexOf("RecordMcvPositionSample(mcv, track, now);", StringComparison.Ordinal);
			Assert.That(guardLoop, Is.LessThan(Safe().IndexOf("if (mcv.IsIdle)", guardLoop, StringComparison.Ordinal)), "sample precedes the idle check");
		}

		[Test]
		public void TheHandoutRowIsChangeOnly()
		{
			var safe = Safe();
			var sameSite = safe.IndexOf("McvDeployFailure.SameHandout(held.Kind, held.Field, kind, field)", StringComparison.Ordinal);
			var row = safe.IndexOf("RecordMcvHandout(mcv, kind, field, center, now);", StringComparison.Ordinal);
			Assert.That(sameSite, Is.GreaterThanOrEqualTo(0), "re-issue check present");
			Assert.That(row, Is.GreaterThan(sameSite), "a re-issue of the same site returns before the row");
		}

		[Test]
		public void TheFailureAndRouteRowsSitOnTheirDecisionPaths()
		{
			var safe = Safe();
			Assert.That(safe, Does.Contain("RecordMcvRouteStart(mcv, fieldIndex, waypoints.Count, waypoints[^1], world.WorldTick);"), "route start row");
			Assert.That(safe, Does.Contain("RecordMcvDeployFailed(mcv, pending, state, now);"), "deploy fail row after the failure is counted");
			Assert.That(safe, Does.Contain("RecordMcvBreaker(mcv, state, Info.McvMaxFailedDeploys, now);"), "breaker row after the failure is counted");
			var counted = safe.IndexOf("mcvDeployFailState[mcv.ActorID] = state;", StringComparison.Ordinal);
			Assert.That(counted, Is.LessThan(safe.IndexOf("RecordMcvDeployFailed(mcv, pending, state, now);", StringComparison.Ordinal)));
		}

		[Test]
		public void TheRowsAddNoRandomnessAndNoNewSwitch()
		{
			var added = Log() + Safe();
			Assert.That(added, Does.Not.Contain("Random"), "no RNG in the module");
			Assert.That(Log(), Does.Not.Contain("ablateMcv"), "no ablation latch of its own: the existing decision switch only");
		}

		[Test]
		public void TheProducedRowIsWrittenOnTheFirstGuardPassOfAnOwnMcv()
		{
			var safe = Safe();
			var newTrack = safe.IndexOf("if (!mcvTracks.TryGetValue(mcv.ActorID, out var track))", StringComparison.Ordinal);
			var call = safe.IndexOf("RecordMcvProduced(mcv, now);", StringComparison.Ordinal);
			var sample = safe.IndexOf("RecordMcvPositionSample(mcv, track, now);", StringComparison.Ordinal);
			Assert.That(newTrack, Is.GreaterThanOrEqualTo(0), "the new-track branch");
			Assert.That(call, Is.GreaterThan(newTrack), "the row is inside the new-track branch, so it is written once per MCV");
			Assert.That(call, Is.LessThan(sample), "the row is written on the first pass, before the position sample");
			Assert.That(Log(), Does.Contain("\"mcv_produced\""), "the decision value");
			Assert.That(Log(), Does.Contain("\"first_seen\""), "the reason value");
		}
	}
}
