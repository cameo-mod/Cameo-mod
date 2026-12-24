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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// UNIT-INTERVAL-EMPTY-QUEUE-01, row ub_interval_giveway. UnitIntervals chooses between units; it does not leave an empty queue empty (build 4: the Japan airfield on the Zero's interval).
	/// The second roll runs only when the first named nothing and the queue holds nothing; only the interval gate is set aside, every other gate is asked as before.
	/// </summary>
	[TestFixture]
	public class UbIntervalGiveWayTest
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

		static int Count(string text, string term) => text.Split(new[] { term }, StringSplitOptions.None).Length - 1;

		// An armed flyer like the Zero or a gunship, and an unarmed one like the Overlord.
		static ActorInfo Armed() => new("armed_flyer", new AircraftInfo(), new AttackAircraftInfo());
		static ActorInfo Unarmed() => new("unarmed_flyer", new AircraftInfo());

		[Test]
		public void OnlyACombatUnitGivesWayAndAMixedPoolOffersOnlyTheArmedOne()
		{
			Assert.That(UnitBuilderBotModuleCA.IntervalYields(true, Armed()), Is.True, "an armed type gives way");
			Assert.That(UnitBuilderBotModuleCA.IntervalYields(true, Unarmed()), Is.False, "an unarmed type keeps its interval");
			Assert.That(UnitBuilderBotModuleCA.IntervalYields(false, Armed()), Is.False, "outside the second roll every interval holds");
			Assert.That(new[] { Armed(), Unarmed() }.Where(a => UnitBuilderBotModuleCA.IntervalYields(true, a)).Select(a => a.Name), Is.EqualTo(new[] { "armed_flyer" }));
		}

		[Test]
		public void TheIntervalGivesWayOnlyWhenThereIsNoChoiceAndTheQueueWouldStandEmpty()
		{
			var running = new Dictionary<string, int> { { "armed_flyer", 100 }, { "unarmed_flyer", 100 } };
			Assert.That(UnitBuilderBotModuleCA.IntervalGiveWayDue(new[] { Armed() }, running, 0, 0), Is.True, "an interval holds a combat unit and the queue is empty");
			Assert.That(UnitBuilderBotModuleCA.IntervalGiveWayDue(new[] { Unarmed() }, running, 0, 0), Is.False, "the Overlord case: an unarmed type keeps its interval");
			Assert.That(UnitBuilderBotModuleCA.IntervalGiveWayDue(new[] { Unarmed(), Armed() }, running, 0, 0), Is.True);
			Assert.That(UnitBuilderBotModuleCA.IntervalGiveWayDue(new[] { Armed() }, new Dictionary<string, int>(), 0, 0), Is.False, "no interval is running");
			Assert.That(UnitBuilderBotModuleCA.IntervalGiveWayDue(new[] { Armed() }, running, 1, 0), Is.False, "the queue holds an item");
			Assert.That(UnitBuilderBotModuleCA.IntervalGiveWayDue(new[] { Armed() }, running, 0, 1), Is.False, "this pass already ordered for the queue");
		}

		[Test]
		public void OffInCodeWithItsOwnRowAndArmedOnlyInTheGenericYamlBlock()
		{
			Assert.That(AblationIds.UbIntervalGiveWay, Is.EqualTo("ub_interval_giveway"));
			Assert.That(RepoFile(Bots + "UnitBuilderBotModuleCA.cs"), Does.Contain("public readonly bool IntervalGiveWay = false;"), "off in code");
			Assert.That(RepoFile(Bots + "UnitBuilderBotModuleCA.IntervalGiveWay.cs"),
				Does.Contain("bool IntervalGiveWayOn => UnitRollOn && Info.IntervalGiveWay && !ablateIntervalGiveWay.Off(player, AblationIds.UbIntervalGiveWay);"), "needs the roll, the switch and the row");

			var yaml = RepoFile("mods/cameo/ai/ai.yaml");
			var generic = yaml.IndexOf("\tUnitBuilderBotModuleCA@generic:\n", StringComparison.Ordinal);
			var classic = yaml.IndexOf("\tUnitBuilderBotModuleCA@classic:\n", StringComparison.Ordinal);
			Assert.That(generic, Is.GreaterThanOrEqualTo(0));
			Assert.That(classic, Is.GreaterThan(generic));
			Assert.That(Count(yaml, "IntervalGiveWay:"), Is.EqualTo(1), "one arm line in the whole file");
			Assert.That(yaml.Substring(generic, classic - generic), Does.Contain("\n\t\tIntervalGiveWay: true\n"), "armed in the generic block");

			var switches = RepoFile("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  ub_interval_giveway: []"), "the needs line");
			Assert.That(switches, Does.Contain("\n  ub_interval_giveway: capability "), "it adds a start and holds nothing");
			Assert.That(switches, Does.Contain("\n    UnitBuilderBotModuleCA@generic:\n      IntervalGiveWay: true\n"), "the group arms the generic module");
		}

		[Test]
		public void OnlyTheIntervalGateIsSetAsideAndOnlyForTheSecondRollAndItsGate()
		{
			var unit = RepoFile(Bots + "UnitBuilderBotModuleCA.cs");
			Assert.That(unit, Does.Contain("if (!IntervalSetAsideFor(name) && Info.UnitIntervals != null &&"), "the gate asks per type");
			Assert.That(Count(unit, "intervalsSetAside"), Is.EqualTo(2), "set and reset around the gate call after the pick");

			var roll = unit.IndexOf("var unit = roll ? ChooseRollUnit(queue, skip)", StringComparison.Ordinal);
			var second = unit.IndexOf("var gaveWay = roll && unit == null && IntervalGiveWayOn && IntervalGiveWayDue(queue.BuildableItems(), activeUnitIntervals, queue.AllQueued().Count(), batch.PendingOf(queue));", StringComparison.Ordinal);
			var none = unit.IndexOf("if (roll && unit == null)", StringComparison.Ordinal);
			Assert.That(roll, Is.GreaterThan(0));
			Assert.That(second, Is.GreaterThan(roll), "after the normal roll");
			Assert.That(none, Is.GreaterThan(second), "before the fill gives up on the queue");
			Assert.That(unit, Does.Contain("intervalsSetAside = gaveWay;\n\t\t\t\t\tvar refusedBy = ShouldBuildReject(name, baselineTried || fromIdleFloor, queue.Info.Type);\n\t\t\t\t\tintervalsSetAside = false;"));

			var part = RepoFile(Bots + "UnitBuilderBotModuleCA.IntervalGiveWay.cs");
			var set = part.IndexOf("intervalsSetAside = true;", StringComparison.Ordinal);
			var call = part.IndexOf("var unit = ChooseRollUnit(queue, skip);", StringComparison.Ordinal);
			var reset = part.IndexOf("intervalsSetAside = false;", StringComparison.Ordinal);
			Assert.That(set, Is.GreaterThan(0));
			Assert.That(call, Is.GreaterThan(set));
			Assert.That(reset, Is.GreaterThan(call), "the flag does not outlive the second roll");
		}
	}
}
