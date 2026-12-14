#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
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
	/// <summary>
	/// ENG-REARM-01 (row ub_capturer_rearm; PT1214-ENG, USER 12-12 "no engineers = a regression"): a consumed capturer type is a first copy of the unit roll again while none is alive or queued and
	/// the engineer owner knows a capturable target. Pure rules plus source pins for the wiring and the DEV-only request trace.
	/// </summary>
	[TestFixture]
	public class CapturerRearm01Test
	{
		const string Bots = "OpenRA.Mods.CA/Traits/BotModules/";

		static string RepoFile(string relative)
		{
			var dir = new DirectoryInfo(AppContext.BaseDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mod.config")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "repository root (mod.config) not found above " + AppContext.BaseDirectory);
			return File.ReadAllText(Path.Combine(dir.FullName, relative)).Replace("\r\n", "\n");
		}

		[Test]
		public void DemandNeedsNoCapturerAnywhereAndAKnownTarget()
		{
			Assert.That(CapturerRearm.Wanted(0, 0, 0, false, 1), Is.True, "none alive, none queued, a target: rearm");
			Assert.That(CapturerRearm.Wanted(1, 0, 0, false, 3), Is.False, "one alive");
			Assert.That(CapturerRearm.Wanted(0, 1, 0, false, 3), Is.False, "one queued: one in production at a time");
			Assert.That(CapturerRearm.Wanted(0, 0, 1, false, 3), Is.False, "one pending in this pass's batch");
			Assert.That(CapturerRearm.Wanted(0, 0, 0, true, 3), Is.False, "one started this tick: its queue item is not visible yet");
			Assert.That(CapturerRearm.Wanted(0, 0, 0, false, 0), Is.False, "no known target: nothing to capture, no demand");
			Assert.That(CapturerRearm.Wanted(0, 0, 0, false, -2), Is.False, "a negative allowance is no target");
		}

		[Test]
		public void TheFlagIsLiftedOnDemandPutBackWithoutItAndNeverTouchesANeverOrderedType()
		{
			Assert.That(CapturerRearm.Step(true, false, true), Is.EqualTo((false, true)), "ordered once + demand: first copy again");
			Assert.That(CapturerRearm.Step(false, true, true), Is.EqualTo((false, true)), "stays lifted while the demand holds");
			Assert.That(CapturerRearm.Step(false, true, false), Is.EqualTo((true, false)), "demand gone: the flag goes back, the boost stops growing");
			Assert.That(CapturerRearm.Step(true, false, false), Is.EqualTo((true, false)), "no demand, nothing lifted: unchanged");
			Assert.That(CapturerRearm.Step(false, false, true), Is.EqualTo((false, false)), "never ordered: the first-copy flag is the original one, not ours to put back");
			Assert.That(CapturerRearm.Step(false, false, false), Is.EqualTo((false, false)));
		}

		[Test]
		public void TheSwitchIsOffByDefaultHasItsRowAndIsArmedOnlyInTheGenericBlock()
		{
			Assert.That(AblationIds.CapturerRearm, Is.EqualTo("ub_capturer_rearm"));
			Assert.That(RepoFile(Bots + "BotModuleLogic/AblationIds.CapturerRearm.cs"), Does.Contain("public const string CapturerRearm = \"ub_capturer_rearm\";"));

			var unit = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(unit, Does.Contain("public readonly bool CapturerRearm = false;"), "OFF by default: only the yaml arms it");

			var half = RepoFile(Bots + "UnitBuilderBotModuleCA.CapturerRearm.cs");
			Assert.That(half, Does.Contain("bool CapturerRearmOn => UnitRollOn && Info.CapturerRearm && !ablateCapturerRearm.Off(player, AblationIds.CapturerRearm);"), "needs the roll, the switch and the row");

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			Assert.That(yaml.Split("\n\t\tCapturerRearm: true").Length - 1, Is.EqualTo(1), "armed exactly once");
			var armed = yaml.IndexOf("\n\t\tCapturerRearm: true", StringComparison.Ordinal);
			Assert.That(armed, Is.GreaterThan(yaml.IndexOf("\tUnitBuilderBotModuleCA@generic:", StringComparison.Ordinal)));
			Assert.That(armed, Is.LessThan(yaml.IndexOf("\tUnitBuilderBotModuleCA@classic:", StringComparison.Ordinal)), "classic untouched");

			var spec = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(spec, Does.Contain("  ub_capturer_rearm: capability"), "effect class: it adds a pick, removes none");
			Assert.That(spec, Does.Contain("  ub_capturer_rearm:                 # ENG-REARM-01").And.Contain("      CapturerRearm: true"));
		}

		[Test]
		public void TheRollLiftsTheFlagBeforeAnyGateReadsItAndTheOrderPutsItBack()
		{
			var unit = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var roll = unit.IndexOf("ActorInfo ChooseRollUnit(", StringComparison.Ordinal);
			Assert.That(roll, Is.GreaterThan(0));
			var body = unit[roll..];
			var rearm = body.IndexOf("RearmCapturerType(a);", StringComparison.Ordinal);
			var skip = body.IndexOf("if (skip.Contains(a.Name))", StringComparison.Ordinal);
			var reject = body.IndexOf("var rejectedBy = ShouldBuildReject(a.Name, true, queue.Info.Type);", StringComparison.Ordinal);
			var first = body.IndexOf("rollFirst = !rollOrdered.Contains(pool[pick].Name);", StringComparison.Ordinal);
			Assert.That(rearm, Is.GreaterThan(0));
			Assert.That(rearm, Is.LessThan(skip), "before every gate of the candidate loop");
			Assert.That(rearm, Is.LessThan(reject));
			Assert.That(rearm, Is.LessThan(first), "the first-copy flag of the pick reads the lifted state");

			// the existing line stays contiguous (UnitAll01Test pins it) and the rearm call follows it
			Assert.That(unit, Does.Contain("if (switchesActive && Info.UnitRoll)\n\t\t\t\trollOrdered.Add(name);"));
			Assert.That(unit, Does.Contain("RearmNoteStarted(name);"));

			var half = RepoFile(Bots + "UnitBuilderBotModuleCA.CapturerRearm.cs");
			Assert.That(half, Does.Contain("rollAvailableSince[typeName] = world.WorldTick;"), "the boost ramp restarts at its base weight");
			Assert.That(half, Does.Not.Contain("BotRng").And.Not.Contain(".Next(").And.Not.Contain("Random"), "no random number: the draw stream is unchanged");
			Assert.That(half, Does.Contain("if (!IsCapturer(candidate))\n\t\t\t\treturn;"), "a non-capturer returns at once: no type list");
			Assert.That(half, Does.Contain("rollGateBatch?.PendingCapturers").And.Contain("capturerStartTick != world.WorldTick"));
		}

		[Test]
		public void TheRequestTraceIsDevOnlyAndNamesTheGateOfEveryFailedExit()
		{
			var half = RepoFile(Bots + "UnitBuilderBotModuleCA.CapturerRearm.cs");
			Assert.That(half, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid RequestFailLog("));
			Assert.That(half, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid CapturerRearmLog("));
			Assert.That(half, Does.Contain("if (intent.FailedSweeps % 5 != 0)\n\t\t\t\treturn;"), "a request logs on sweeps 0, 5, 10 ...: a bounded number of rows");

			var unit = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			var build = unit.IndexOf("bool BuildUnit(IBot bot, BuildIntent intent", StringComparison.Ordinal);
			var end = unit.IndexOf("bool PermanentlyInvalidBuildRequest(", build, StringComparison.Ordinal);
			var body = unit[build..end];
			Assert.That(body, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tstring requestFail = \"no_buildable_queue\";"));
			Assert.That(body, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\t\t\tRequestFailLog(intent, \"should_build:\" + (ShouldBuildReject(name, true, null) ?? \"paygo_delay\"), actorInfo, batch);\n#endif"));
			Assert.That(body, Does.Contain("requestFail = queue == null ? \"no_free_slot\" : admit ? requestFail : \"queue_cannot_build\";"));
			Assert.That(body, Does.Contain("\"headroom\" : !CapturerCapAdmitsWithPending(actorInfo, batch) ? \"capturer_pending\" : \"aircraft\";"));
			Assert.That(body, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tRequestFailLog(intent, requestFail, actorInfo, batch);\n#endif\n\t\t\tforeach (var observer in UnitObservers)\n\t\t\t\tobserver.UnitProductionSkipped(player, world.WorldTick, name, \"no_queue\");"));
			Assert.That(body, Does.Not.Contain("hub.Sink"), "the trace goes through the DEV RollLog only");
		}
	}
}
