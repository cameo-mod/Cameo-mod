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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// CRASH-BBQ-01 (USER playtest 2026-12-11, master a7562d667, Imminent Destruction, tick ~16517): NullReferenceException in
	// BaseBuilderQueueManagerCA.ChooseBuildLocation, the refinery handoff. Under the Single and Hybrid queue types the queue's actor is
	// the player actor, which has no IOccupySpace, so Actor.Location (OccupiesSpace.TopLeft) throws. Source pins: no queue-actor cell
	// is read through Location in the base builder's queue manager; the cell goes through CellOf (null for an actor with no space).
	[TestFixture]
	public sealed class CrashBbq01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void NoQueueActorCellIsReadThroughLocation()
		{
			var dir = Path.Combine(AppContext.BaseDirectory, "source", "mods", "CA", "Traits", "BotModules", "BotModuleLogic");
			var files = Directory.GetFiles(dir, "BaseBuilderQueueManagerCA*.cs");
			Assert.That(files.Length, Is.GreaterThan(1), "the partial files are in the test's source copy");
			foreach (var f in files)
			{
				var text = File.ReadAllText(f);
				foreach (var banned in new[] { "queue.Actor.Location", "queue.Actor.CenterPosition", "producer.Location", "producer.CenterPosition", "handoffYard.Location" })
					Assert.That(text.Contains(banned), Is.False, Path.GetFileName(f) + " reads " + banned);
			}
		}

		[Test]
		public void TheHandoffCellComesFromCellOf()
		{
			var text = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.cs");
			Assert.That(text, Does.Contain("internal static CPos? CellOf(Actor actor) => actor?.OccupiesSpace != null ? actor.Location : null;"));
			Assert.That(text, Does.Contain("var handoffCell = CellOf(handoffYard);"));
			Assert.That(text, Does.Contain("handoffId, handoffCell ?? handoffField.Value, fartherCells,"), "the farther tier measures from the bound field when the yard has no cell");

			var p1 = Source("mods/CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ExpYardP1.cs");
			Assert.That(p1, Does.Contain("CellOf(queue.Actor) ?? baseBuilder.GetBaseCenterForActor(refinery)"));
		}

		[Test]
		public void ThePlannerForcedLineDoesNotReadAShapelessProducer()
		{
			var text = Source("mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.cs");
			Assert.That(text, Does.Not.Contain("baseCenter ?? producer.Location"));
			Assert.That(text.Split("producer.OccupiesSpace != null ? producer.Location : default").Length - 1, Is.EqualTo(1));
		}
	}
}
