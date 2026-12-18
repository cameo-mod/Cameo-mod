#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	// REF-LOSS-CANCEL-01 (USER 12-14; Orchestrator ruling on ECON-STATE-02 item 3; row ref_loss_cancel_01). With the last refinery lost the building in
	// production is cancelled and the refinery goes next, past A5 and S1. The pure rule and the S1 stage are tested directly, the glue by source pins.
	[TestFixture]
	public sealed class RefLossCancel01Test
	{
		const string Dir = "mods/CA/Traits/BotModules/BotModuleLogic/";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void LostNeedsNoRefineryAnywhereAYardAndAPlaceableRefinery()
		{
			Assert.That(RefLossCancelCA.Lost(0, 0, 1, true), Is.True);
			Assert.That(RefLossCancelCA.Lost(1, 0, 1, true), Is.False, "a refinery stands");
			Assert.That(RefLossCancelCA.Lost(0, 1, 1, true), Is.False, "a refinery is queued or ready");
			Assert.That(RefLossCancelCA.Lost(0, 0, 0, true), Is.False, "no yard to rebuild it");
			Assert.That(RefLossCancelCA.Lost(0, 0, 1, false), Is.False, "no refinery can be placed (not buildable or banned for space)");
		}

		[Test]
		public void OnlyAUniqueNonRefineryNonDefenceNonYardEntryIsCancelled()
		{
			Assert.That(RefLossCancelCA.MayCancel(false, false, false, false, 1), Is.True);
			Assert.That(RefLossCancelCA.MayCancel(false, true, false, false, 1), Is.False, "never the refinery");
			Assert.That(RefLossCancelCA.MayCancel(false, false, true, false, 1), Is.False, "queued defences are never cancelled (USER 12-08)");
			Assert.That(RefLossCancelCA.MayCancel(false, false, false, true, 1), Is.False, "never a yard");
			Assert.That(RefLossCancelCA.MayCancel(false, false, false, false, 2), Is.False, "two same-name entries: the cancelled one is not provable");
			Assert.That(RefLossCancelCA.MayCancel(false, false, false, false, 0), Is.False);
			Assert.That(RefLossCancelCA.MayCancel(true, false, false, false, 1), Is.False, "a READY building waiting for placement is placed, never cancelled (Fable F1)");
		}

		[Test]
		public void S1OffersNoPowerPlantWhileTheRefineryIsLost()
		{
			var s = new BaseBuildSnapshot { HasPowerManager = true, ExcessPower = -100, PowerMargin = 0, PowerType = "powr", PowerTypeAmount = 100 };
			var before = BaseBuildPlanCA.StageCandidates(BaseBuildStage.S1Power, s, new MersenneTwister(1)).Select(c => c.Name).ToList();
			s.RefineryLostFirst = true;
			var lost = BaseBuildPlanCA.StageCandidates(BaseBuildStage.S1Power, s, new MersenneTwister(1)).Select(c => c.Name).ToList();
			Assert.That(lost, Is.Empty, "the refinery (S2) takes the start");
			Assert.That(before, Is.EqualTo(new[] { "powr" }), "off: S1 offers the power plant as before");
			Assert.That(Source(Dir + "BaseBuildPlanCA.cs"), Does.Contain("if (PowerShort(s) && !s.RefineryLostFirst)"));
		}

		[Test]
		public void TheWiringIsBehindTheRowAndFollowsTheCancelBinding()
		{
			var glue = Source(Dir + "BaseBuilderQueueManagerCA.RefLossCancel01.cs");
			Assert.That(glue, Does.Contain("baseBuilder.RefLossCancelArmed && PipelineOn && !ablateRefLossCancel.Off(player, AblationIds.RefLossCancel01)"));
			Assert.That(glue, Does.Contain("if (!RefLossCancelOn || ThisQueueKind == QueueKind.Defence)\n\t\t\t\treturn false;"), "never the defence queue");
			Assert.That(glue, Does.Contain("BaseBuilderQueueEvalCA.CancelBindTarget(queue.AllQueued(), i => i.Item, name, current);"));
			Assert.That(glue, Does.Contain("BotQueueTransitionReason.RefineryLost, BotQueueCancellationClass.Production);"), "the cancel has its own terminal reason");
			Assert.That(glue, Does.Contain("RefLossCancelCA.MayCancel(current.Done, "), "the READY state is read (Fable F1)");
			Assert.That(glue, Does.Contain("|| !refLossCancelled.Add(queue.Actor.ActorID))"), "one cancel per producer per lost episode: no cancel loop (Fable F3)");
			Assert.That(glue, Does.Contain("if (!refLossState)\n\t\t\t\trefLossCancelled.Clear();"));

			var queue = Source(Dir + "BaseBuilderQueueManagerCA.cs");
			Assert.That(queue, Does.Contain("if (RefLossCancel(bot, queue, currentBuilding))\n\t\t\t\treturn true;"));

			var pipeline = Source(Dir + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("&& !RefLossRefineryFirst(queue, info))"), "A5 exemption: the refinery is never swapped for a power plant");
			Assert.That(pipeline, Does.Contain("RefineryLostFirst = RefineryLost(queue),"));

			Assert.That(AblationIds.RefLossCancel01, Is.EqualTo("ref_loss_cancel_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().RefLossCancel, Is.False, "off in code");
			Assert.That(Source("packaging/ai.yaml"), Does.Contain("\t\tRefLossCancel: true\n"));
		}
	}
}
