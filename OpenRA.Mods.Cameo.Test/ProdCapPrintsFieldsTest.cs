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
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// PROD-CAP-01 A' (DESIGN_02 §3, Fable F1/F2/T1): the capacity fields ride on the existing prod_cap line, after the sink check.
	// Source pins only: the trigger (ProdCapShort) gets no new condition, and the old key name is gone.
	[TestFixture]
	public sealed class ProdCapPrintsFieldsTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string ProdCap() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs");

		static string Pipeline() => Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.Pipeline01.cs");

		static readonly string[] Keys =
		{
			"capacity_short_since", "idle_queues", "pending_producers", "unpaid_commitments", "accepted_order", "accepted_tick",
		};

		[Test]
		public void TheSixFieldsSitOnTheProdCapLineAfterTheSinkCheck()
		{
			var text = ProdCap();
			var sinkCheck = text.IndexOf("if (sink == null || !sink.Enabled)", StringComparison.Ordinal);
			var line = text.IndexOf("sink.Commit(BotDecisionLine.Begin(\"decision\", world.WorldTick, \"base_builder\")", StringComparison.Ordinal);

			Assert.That(sinkCheck, Is.GreaterThan(0), "the sink check is present");
			Assert.That(line, Is.GreaterThan(sinkCheck), "the prod_cap line is written after the sink check");

			foreach (var key in Keys)
			{
				var at = text.IndexOf("(\"" + key + "\"", StringComparison.Ordinal);
				Assert.That(at, Is.GreaterThan(line), key + " is on the prod_cap line");
				Assert.That(text.IndexOf("(\"" + key + "\"", at + 1, StringComparison.Ordinal), Is.EqualTo(-1), key + " is written once");
			}
		}

		[Test]
		public void TheOldFeasibleNameIsGone()
		{
			Assert.That(ProdCap(), Does.Not.Contain("feasible_idle_queues"), "idle_queues is the only name (Fable F1)");
		}

		[Test]
		public void ProdCapShortHasNoNewCondition()
		{
			var text = ProdCap();
			var from = text.IndexOf("bool ProdCapShort(BaseBuildSnapshot snapshot)", StringComparison.Ordinal);
			var to = text.IndexOf("int PendingProducers()", StringComparison.Ordinal);
			var body = text.Substring(from, to - from);

			Assert.That(body, Does.Contain("if (snapshot.DefenceQueue || !ProdCapOn)"), "the trigger is unchanged");
			foreach (var key in Keys)
				Assert.That(body, Does.Not.Contain(key), key + " is not read by the trigger");
		}

		[Test]
		public void ThePickHookSetsAcceptedOrderAndTickTogetherAfterAdmission()
		{
			var text = Pipeline();
			var admit = text.IndexOf("if (!AdmitPlanned(bot, queue, item, pickStage, snapshot.DefenceThreatSeen, pickCandidate != null && pickCandidate != pickName))", StringComparison.Ordinal);
			var set = text.IndexOf("prodCapAccepted = item.Name; prodCapAcceptedTick = world.WorldTick;", StringComparison.Ordinal);

			Assert.That(admit, Is.GreaterThan(0), "the admission call is present");
			Assert.That(set, Is.GreaterThan(admit), "the accepted name and tick are set after AdmitPlanned, in the same statement pair");
		}
	}
}
