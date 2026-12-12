#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// BOT_ARMY_ESTIMATE_AND_CONTEST_RAMP_DESIGN_02 slice E0 part b: the shadow host. The forget step reports what it drops without changing the table,
	// the own-production window is exact integer maths, and the source pins keep the fog-honesty rules (the death is read in one place, the switch is off in code).
	[TestFixture]
	public sealed class EnemyArmyEstimateHostTest
	{
		const int Timeout = 30000;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static Dictionary<uint, ObservedActor> Table() => new()
		{
			[1] = new ObservedActor { ActorID = 1, Location = new CPos(2, 2), LastSeenTick = 100, Combat = true, Value = 300 },
			[2] = new ObservedActor { ActorID = 2, Location = new CPos(9, 9), LastSeenTick = 100, Combat = true, Value = 500 },
			[3] = new ObservedActor { ActorID = 3, Location = new CPos(9, 9), LastSeenTick = 100, Building = true, Value = 900 },
		};

		[Test]
		public void TheCallbackSeesEveryDroppedRecordWithItsInViewFlagAndTheTableIsTheSameAsWithout()
		{
			bool InView(CPos c) => c == new CPos(2, 2);
			var seen = new List<(uint Id, bool InView)>();
			var withCallback = Table();
			var without = Table();

			BotFogMemory.ForgetUnseen(withCallback, new HashSet<uint>(), InView, 100 + Timeout + 1, Timeout, (record, inView) => seen.Add((record.ActorID, inView)));
			BotFogMemory.ForgetUnseen(without, new HashSet<uint>(), InView, 100 + Timeout + 1, Timeout);

			Assert.That(withCallback.Keys, Is.EquivalentTo(without.Keys));
			Assert.That(withCallback.Keys, Is.EquivalentTo(new uint[] { 3 }), "the building stays, both units go (one in view, one on the timeout)");
			Assert.That(seen, Is.EquivalentTo(new[] { (1u, true), (2u, false) }));
		}

		[Test]
		public void AUnitOutOfViewBeforeTheTimeoutIsNotReported()
		{
			var seen = new List<uint>();
			var table = Table();
			BotFogMemory.ForgetUnseen(table, new HashSet<uint>(), _ => false, 500, Timeout, (record, _) => seen.Add(record.ActorID));

			Assert.That(seen, Is.Empty);
			Assert.That(table.Count, Is.EqualTo(3));
		}

		[Test]
		public void AVisibleRecordIsNeverReported()
		{
			var seen = new List<uint>();
			var table = Table();
			BotFogMemory.ForgetUnseen(table, new HashSet<uint> { 1, 2 }, _ => true, 500, Timeout, (record, _) => seen.Add(record.ActorID));

			Assert.That(seen, Is.EquivalentTo(new uint[] { 3 }), "only the building that is not in the visible set, its cell being in view");
		}

		[Test]
		public void TheOwnWindowGivesTheRatePerBuildingAndTheArmyShare()
		{
			var window = new EnemyEstimateOwnWindow();
			Assert.That(window.RatePerBuildingMilli(2), Is.EqualTo(0), "no sample yet");

			window.Add(0, 0, 0, 3000);
			Assert.That(window.RatePerBuildingMilli(2), Is.EqualTo(0), "one sample is no rate");

			window.Add(1500, 3000, 6000, 3000);
			Assert.That(window.RatePerBuildingMilli(2), Is.EqualTo(3000 * 1000 / 1500 / 2), "1000 milli per building");
			Assert.That(window.SharePermille(), Is.EqualTo(500));
			Assert.That(window.RatePerBuildingMilli(0), Is.EqualTo(0), "no production building");
		}

		[Test]
		public void TheOwnWindowForgetsWhatLeftTheWindow()
		{
			var window = new EnemyEstimateOwnWindow();
			window.Add(0, 0, 0, 3000);
			window.Add(150, 10000, 10000, 3000);
			for (var tick = 300; tick <= 3300; tick += 150)
				window.Add(tick, 10000, 10000 + tick, 3000);

			Assert.That(window.RatePerBuildingMilli(1), Is.EqualTo(0), "the burst at tick 150 is older than the window");
			Assert.That(window.SharePermille(), Is.EqualTo(0));
		}

		[Test]
		public void TheOwnWindowShareIsCappedAtAll()
		{
			var window = new EnemyEstimateOwnWindow();
			window.Add(0, 0, 0, 3000);
			window.Add(150, 900, 600, 3000);
			Assert.That(window.SharePermille(), Is.EqualTo(1000));
		}

		[Test]
		public void TheSwitchIsOffInCodeAndTheDeathIsReadInOnePlace()
		{
			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(situation, Does.Contain("public readonly bool EnemyEstimate = false;"), "off in code, armed in yaml");

			var memory = Source("mods/Cameo/Traits/BotModules/BotFogMemory.cs");
			var host = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs");

			// The memory pass never reads whether an enemy actor is alive; the removal hook is the one place.
			Assert.That(memory, Does.Not.Contain("IsDead"));
			Assert.That(Regex.Matches(host, @"\.IsDead\b").Count, Is.EqualTo(1));
			Assert.That(host, Does.Contain("if (!actor.IsDead && !actor.WillDispose)"));
			Assert.That(host, Does.Contain("viewer.World.ActorRemoved += OnActorRemoved;"));

			// Team view = a member's shroud at the removal tick, never CanBeViewedByPlayer (the actor is out of the world).
			Assert.That(host, Does.Not.Contain("CanBeViewedByPlayer(").And.Not.Contain("Disposed"));
		}

		// USER 12-12 "everything must be learnable": every behaviour number of the estimate is a registered learned prior, read through RefineryLearn.Resolve.
		[Test]
		public void EveryEstimateNumberIsARegisteredLearnedKnobReadAtRuntime()
		{
			var registry = Source("packaging/learnables.yaml");
			var host = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs");
			var keys = new[]
			{
				EnemyEstimateKnobs.Hold, EnemyEstimateKnobs.Memory, EnemyEstimateKnobs.Mirror, EnemyEstimateKnobs.BaseStale, EnemyEstimateKnobs.UnseenCap,
				EnemyEstimateKnobs.SpendShareFloor, EnemyEstimateKnobs.IncomePerRefinery, EnemyEstimateKnobs.IncomePerHarvester, EnemyEstimateKnobs.OwnWindow,
			};

			foreach (var key in keys)
			{
				Assert.That(registry, Does.Contain("\n    " + key + ":\n        rank: "), key + " has a registry row");
				Assert.That(host, Does.Contain("EstimateKnob(EnemyEstimateKnobs."), key);
			}

			Assert.That(Regex.Matches(host, @"EstimateKnob\(EnemyEstimateKnobs\.").Count, Is.EqualTo(keys.Length), "one runtime read per registered knob");

			// No bare Info number reaches the core: each Est* field is read only as the prior argument of EstimateKnob.
			foreach (Match use in Regex.Matches(host, @"info\.Est\w+"))
			{
				var line = host.Substring(host.LastIndexOf('\n', use.Index) + 1);
				line = line.Substring(0, line.IndexOf('\n'));
				Assert.That(line, Does.Contain("EstimateKnob("), "info." + use.Value + " is a prior of a learned knob: " + line.Trim());
			}
		}

		[Test]
		public void ALearnedFactorScalesThePriorWithinTheBounds()
		{
			Assert.That(OpenRA.Mods.CA.Traits.RefineryLearn.Resolve(null, EnemyEstimateKnobs.Hold, 3000, 750, 9000), Is.EqualTo(3000), "no provider = the prior");
			Assert.That(OpenRA.Mods.CA.Traits.RefineryLearn.Resolve(null, EnemyEstimateKnobs.Hold, 20000, 750, 9000), Is.EqualTo(9000), "the prior is clamped too");
		}

		// Fable review 3eeb4a33 F4: no reader yet, so a release build installs no hook and creates no core.
		[Test]
		public void TheEstimateRunsOnlyInDevBuildsWhileThereIsNoReader()
		{
			var host = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs");
			Assert.That(host, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\tconst bool DevBuild = true;\n#else\n\t\tconst bool DevBuild = false;\n#endif"));
			Assert.That(host, Does.Contain("internal bool EstimateOn => DevBuild && info.EnemyEstimate;"));
			Assert.That(host, Does.Not.Contain("!info.EnemyEstimate"), "every gate reads EstimateOn");

			var situation = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(situation, Does.Contain("fogged && fogMemory.EstimateOn ? BuildEstimateOwn"));
			Assert.That(situation, Does.Contain("if (fogMemory.EstimateOn)\n\t\t\t\t\t\tfogMemory.AdvanceEstimate"));
		}

		// Fable review 3eeb4a33 F1: a death the team saw leaves the located sum at the next pass, booked once, and the note outlives the memory time while a table holds the id.
		[Test]
		public void ADeathTheTeamSawLeavesTheLocatedSumEvenWhenTheViewerDoesNotSeeTheCell()
		{
			var host = Source("mods/Cameo/Traits/BotModules/BotFogMemory.Estimate.cs");
			Assert.That(host, Does.Contain("goneInView.TryGetValue(record.ActorID, out var gone) && gone.Owner == enemy"));
			Assert.That(host, Does.Contain("goneInView[record.ActorID] = (gone.Owner, gone.Tick, true);"));
			Assert.That(host, Does.Contain("if (note.Counted)\n\t\t\t\t\treturn;"), "the forget step never books it a second time");
			Assert.That(host, Does.Contain("!(tables.TryGetValue(pair.Value.Owner, out var held) && held.ContainsKey(pair.Key))"), "the prune keeps a note while a table holds the id");
			Assert.That(Regex.Matches(host, @"RemovalKind\.SeenDying").Count, Is.EqualTo(2), "the Unlocated settle and the located sum book it through the core; the forget step books it through LeftSightInView");
		}

		[Test]
		public void TheFiveArgumentForgetStepIsTheCallbackStepWithNoCallback()
		{
			var memory = Source("mods/Cameo/Traits/BotModules/BotFogMemory.cs");
			Assert.That(memory, Does.Contain("ForgetUnseen(table, visibleIds, cellVisible, tick, timeoutTicks, null);"));
			Assert.That(memory, Does.Contain("estimate == null ? null : (record, inView) => EstimateForgotten(estimate, record, inView)"));
			Assert.That(memory, Does.Contain("var estimate = EstimatePassBegin(enemy);"));
			Assert.That(Regex.Matches(memory, @"if \(estimate != null\)").Count, Is.EqualTo(2), "the two sighting sites, nothing else, run estimate code");
		}
	}
}
