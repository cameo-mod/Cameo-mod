#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// SUPPORT-POWER-VISION-MEMO-01: the same scores and the same candidates with one visibility test per actor per tick.
	[TestFixture]
	public sealed class SupportPowerVisionMemo01Test
	{
		[Test]
		public void TheGateIsTheEnginesTestForEveryCombination()
		{
			foreach (var term in new[] { 0, 500 })
			{
				foreach (var aim in new[] { false, true })
				{
					foreach (var view in new[] { false, true })
					{
						var memo = new SupportPowerVisionMemo<int>(_ => aim, _ => view);
						var engine = aim && view ? term : 0;

						Assert.That(memo.Gate(1, term), Is.EqualTo(engine), $"term {term} aim {aim} view {view}");
						Assert.That(memo.Gate(1, term), Is.EqualTo(engine), $"again: term {term} aim {aim} view {view}");
						Assert.That(memo.Viewable(1), Is.EqualTo(view));
					}
				}
			}
		}

		[Test]
		public void EachItemIsAskedOnceUntilTheNextTick()
		{
			var aimAsked = new List<int>();
			var viewAsked = new List<int>();
			var memo = new SupportPowerVisionMemo<int>(
				i =>
				{
					aimAsked.Add(i);
					return i != 2;
				},
				i =>
				{
					viewAsked.Add(i);
					return i != 3;
				});

			for (var round = 0; round < 50; round++)
			{
				Assert.That(memo.Gate(1, 7), Is.EqualTo(7));
				Assert.That(memo.Gate(2, 7), Is.EqualTo(0));
				Assert.That(memo.Gate(3, 7), Is.EqualTo(0));
				Assert.That(memo.Gate(4, 0), Is.EqualTo(0));
			}

			Assert.That(aimAsked, Is.EqualTo(new[] { 1, 2, 3 }), "a term of 0 asks nothing");
			Assert.That(viewAsked, Is.EqualTo(new[] { 1, 3 }), "an item the bot cannot aim at is not asked whether it is seen");

			memo.Clear();
			Assert.That(memo.Viewable(1));
			Assert.That(memo.Gate(1, 7), Is.EqualTo(7));
			Assert.That(aimAsked, Is.EqualTo(new[] { 1, 2, 3, 1 }));
			Assert.That(viewAsked, Is.EqualTo(new[] { 1, 3, 1 }));
		}

		static string Source(string path, [System.Runtime.CompilerServices.CallerFilePath] string testPath = "") =>
			File.ReadAllText(Path.Combine(Path.GetDirectoryName(testPath), "..", path)).Replace("\r\n", "\n");

		[Test]
		public void TheEngineTestTheMemoStandsForIsUnchanged()
		{
			var engine = Source("engine/OpenRA.Mods.AS/Traits/BotModules/BotModuleLogic/SupportPowerDecisionAS.cs");
			Assert.That(engine, Does.Contain("if (!ignoreVisibility && (!a.IsTargetableBy(firedBy.PlayerActor) || !a.CanBeViewedByPlayer(firedBy)))"));
		}

		[Test]
		public void TheRowIsItsOwnNeutralSwitchAndTheOldPathStays()
		{
			Assert.That(new SupportPowerSliceBotModuleInfo().VisionMemo, Is.False);

			var switches = Source("tools/ai/increment_switches.yaml");
			Assert.That(switches, Does.Contain("\n  support_power_vision_memo_01: neutral"));
			Assert.That(switches, Does.Contain("\n    SupportPowerSliceBotModule:\n      VisionMemo: true\n"));
			Assert.That(Source("mods/cameo/ai/ai.yaml"), Does.Contain("\n\t\tVisionMemo: true\n"));

			var q = Source("OpenRA.Mods.Cameo/Traits/BotModules/SupportPowerSliceBotModule.Quota.cs");
			Assert.That(q, Does.Contain("public bool Legal(Actor candidate) => module.Info.VisionMemo ? module.LegalOnce(candidate, decision) : module.Legal(candidate, decision);"));
			Assert.That(q, Does.Contain("if (module.Info.VisionMemo && !decision.IgnoreVisibility)"));
			Assert.That(q, Does.Contain("return consideration.GetAttractiveness(a, player.RelationshipWith(a.Owner), player, decision.IgnoreVisibility);"));
			Assert.That(q, Does.Contain("vision.Clear();"), "no answer is kept past its tick");
		}
	}
}
