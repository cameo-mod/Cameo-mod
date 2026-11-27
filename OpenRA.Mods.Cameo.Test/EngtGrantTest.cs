#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Dev;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGT-GRANT-01 (Opus GO 2026-11-27): the Frans transport provider is granted to the 11 tier bots so ENGDROP can fire. Three things are
	// pinned: the exact grant, the own ablation row (off = no provider = the behaviour before the grant), and the fog gate on drop targets.
	[TestFixture]
	public sealed class EngtGrantTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static readonly string[] Tiers = { "noob", "easiest", "veryeasy", "easy", "medium", "hard", "veryhard", "brutal", "challenger", "unbeatable", "cameogod" };

		[Test]
		public void TheGrantReachesExactlyTheElevenTierBots()
		{
			var m = Regex.Match(Source("packaging/ai.yaml"), "\tGrantConditionOnBotOwner@engttransport:\n\t\tCondition: engt-transport\n\t\tBots: ([^\n]+)\n");
			Assert.That(m.Success, Is.True);
			var bots = m.Groups[1].Value.Split(',').Select(b => b.Trim()).ToArray();
			Assert.That(bots, Is.EqualTo(Tiers), "11 tiers in ladder order, no classic, no fransbot-only list, no exploit personality");
			Assert.That(bots, Does.Not.Contain("classic"));
		}

		[Test]
		public void TheGrantHasItsOwnAblationRowAndOffMeansNoProvider()
		{
			Assert.That(AblationIds.EngtTransport, Is.EqualTo("engt_transport"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("engt_transport"));

			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs").Replace("\r\n", "\n");
			Assert.That(engineer, Does.Contain("AblationLatch ablateEngtTransport;"));
			// Off = TransportProvider() is null, the same value every tier bot saw before the grant (the module was disabled, so no enabled provider).
			Assert.That(engineer, Does.Contain("ablateEngtTransport.Off(player, AblationIds.EngtTransport) ? null"));
			Assert.That(Regex.Matches(engineer, "TraitsImplementing<IBotCaptureTransportProvider>").Count, Is.EqualTo(1), "TransportProvider() is the only way the module finds a provider, so the one gate covers every drop path");
		}

		[Test]
		public void EveryDropPathPassesTheFogGate()
		{
			var engineer = Source("mods/Cameo/Traits/BotModules/EngineerBotModule.cs").Replace("\r\n", "\n");
			Assert.That(new EngineerBotModuleInfo().DropTargetsFogSafe, Is.True);
			// Own ablation row (Opus ruling): off = the old omniscient pool.
			Assert.That(AblationIds.DropTargetsFogSafe, Is.EqualTo("drop_targets_fog_safe"));
			Assert.That(AblationSpec.RegistryIds(), Does.Contain("drop_targets_fog_safe"));
			Assert.That(engineer, Does.Contain("ablateDropFog.Off(player, AblationIds.DropTargetsFogSafe)"));
			Assert.That(engineer, Does.Contain("t.CanBeViewedByPlayer(player)"));
			Assert.That(engineer, Does.Contain("player.FrozenActorLayer?.FromID(t.ActorID)"));
			// Scheduler pool (Trigger A and B) and the choke point of every run (scheduler and the legacy TransportChance roll).
			Assert.That(engineer, Does.Contain("&& DropTargetKnown(t)\n"));
			Assert.That(engineer, Does.Contain("if (!DropTargetKnown(first))\n\t\t\t\treturn 0;"));
			Assert.That(engineer, Does.Contain("&& !EscortEligible(t) && DropTargetKnown(t)));"));
		}
	}
}
