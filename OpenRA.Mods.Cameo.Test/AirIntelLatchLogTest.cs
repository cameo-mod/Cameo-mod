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
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// CRAWL_FULL_COMMIT_DESIGN_02 slice S1 (section 7, D8): the DEV row air_intel_latch names the remembered actor that opened the air-intel latch. Log only.
	[TestFixture]
	public sealed class AirIntelLatchLogTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheRowNamesTheEnemyTheActorAndTheKind()
		{
			var producer = AirIntelLatchLog.Line(2, 4100, "Multi3", "afld", false, new CPos(70, 12), 3980).Build();
			Assert.That(producer, Does.StartWith("{\"v\":1,\"kind\":\"decision\",\"t\":4100,\"module\":\"master_ai\",\"seat\":2,"));
			Assert.That(producer, Does.Contain("\"decision\":\"air_intel_latch\",\"reason\":\"producer\",\"enemy\":\"Multi3\",\"actor\":\"afld\",\"opened_by\":\"producer\",\"cx\":70,\"cy\":12,\"seen_tick\":3980"));

			var aircraft = AirIntelLatchLog.Line(2, 4100, null, null, true, new CPos(1, 2), 4100).Build();
			Assert.That(aircraft, Does.Contain("\"reason\":\"aircraft\",\"enemy\":\"\",\"actor\":\"\",\"opened_by\":\"aircraft\""));
		}

		[Test]
		public void TheRowIsWrittenWhereTheLatchOpensAndIsDevOnly()
		{
			var master = Source("mods/Cameo/Traits/BotModules/BotSituation.cs");
			Assert.That(master, Does.Contain("if (seen.Aircraft || seen.ProducesAircraft)\n\t\t\t\t{\n\t\t\t\t\tNoteAirIntelLatch(enemy, seen);\n\t\t\t\t\treturn true;\n\t\t\t\t}"));
			Assert.That(master.Split(new[] { "NoteAirIntelLatch(" }, StringSplitOptions.None).Length - 1, Is.EqualTo(2), "the method and one call site");
			Assert.That(master, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tvoid NoteAirIntelLatch(OpenRA.Player enemy, ObservedActor seen)\n\t\t{\n#if CAMEO_DEV_LOGGING\n"),
				"a release build compiles the call away and the body out");

			// The latch itself is unchanged: lazy scan, one add.
			Assert.That(master, Does.Contain("latchedEnemies.Contains(enemyInternalName) || (airSighted() && latchedEnemies.Add(enemyInternalName));"));
		}
	}
}
