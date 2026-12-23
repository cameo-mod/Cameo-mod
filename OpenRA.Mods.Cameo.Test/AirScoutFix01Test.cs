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
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// AIR-SCOUT-01 fix-forward on 3faadd56 (Fable N1-N4): a pick is spaced after every success, a grid fallback is taken only if usable,
	// an empty frontier stops rescanning, the scout gate has an ablation, and the start cells are warmed at load when the scout is on.
	[TestFixture]
	public sealed class AirScoutFix01Test
	{
		const string Scout = "mods/CA/Traits/BotModules/Squads/States/AirScoutStatesCA.cs";
		const string Part = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.AirScoutThreat.cs";
		const string Ablation = "mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.AirScout.cs";
		const string Manager = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void APickIsSpacedAfterEverySuccessNotOnlyAfterAFailure()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("nextPickTick = now + ReissueTicks;"), "N1: a successful pick spaces the next pick");
			Assert.That(src, Does.Contain("nextPickTick = now + NoAimRetryTicks;"), "a failed pick holds");
		}

		[Test]
		public void TheGridFallbackIsTakenOnlyWhenUsable()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("var cell = grid[BotRng.For(owner.Bot, nameof(AirScoutStateCA)).Next(0, grid.Length)];"));
			Assert.That(src, Does.Contain("if (!Usable(cell))\n\t\t\t\t\treturn null;"), "N1: an explored grid cell ends the pick, it is not taken");
		}

		[Test]
		public void AnEmptyFrontierIsRememberedAndNotRescanned()
		{
			var src = Source(Scout);

			Assert.That(src, Does.Contain("bool frontierExhausted;"), "N2: the exhausted flag");
			Assert.That(src, Does.Contain("if (!chosen.HasValue && !frontierExhausted)"), "the frontier is read only while not exhausted");
			Assert.That(src, Does.Contain("frontierExhausted = frontierCache.Count == 0;"), "set when the rebuild is still empty");
		}

		[Test]
		public void TheScoutGateHasAnAblationAndTheRowIdIsRegistered()
		{
			var part = Source(Part);
			var ids = Source(Ablation);

			Assert.That(part, Does.Contain("AblationLatch ablateAirScout;"), "N3: an ablation latch on the scout gate");
			Assert.That(part, Does.Contain("internal bool AirScoutOn => Info.AirScoutOn && !ablateAirScout.Off(Player, AblationIds.AirScout);"));
			Assert.That(ids, Does.Contain("public const string AirScout = \"air_scout\";"), "N3: the ablation id matches the switch row");
		}

		[Test]
		public void TheStartCellsAreWarmedAtLoadWhenTheScoutIsOn()
		{
			var manager = Source(Manager);

			Assert.That(manager, Does.Contain("if (Info.InfantryRush || Info.AirScoutOn)\n\t\t\t\tInfantryRushStarts();"), "N4: no first-use spike after tick 10 for the scout's start read");
		}
	}
}
