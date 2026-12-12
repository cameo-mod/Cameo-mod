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
	// E4-b: the reader wiring (design 02 section 2.8, addendum 03). Source pins only: the switch FightQuoteOne is off in code, so the legacy path stays
	// byte-for-byte the same, and the quote is read only when the switch is on.
	[TestFixture]
	public sealed class E4FightQuote02Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheSwitchIsOffInCodeAndNamedInTheInfo()
		{
			var info = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.FightQuote.cs");
			Assert.That(info, Does.Contain("public readonly bool FightQuoteOne = false;"), "E4-b ships off in code");
		}

		[Test]
		public void TheTeamLeadEngageReadSplitsTheSeenSumOnlyUnderTheSwitch()
		{
			var blob = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.ArmyBlob.cs");
			Assert.That(blob, Does.Contain("var split = FightQuoteOneOn;"), "the split is read from the switch");
			Assert.That(blob, Does.Contain("if (SeenIsStaticDefence(a.Info))"), "the seen split uses the defence test");
			Assert.That(blob, Does.Contain("return FightQuoteAt(target, seenMobile, seenStatic);"), "under the switch the quote is the new one");
			Assert.That(blob, Does.Contain("return EngageQuote.Enemy(seen, remembered);"), "the legacy return stays for the switch-off path");
		}

		[Test]
		public void TheQuoteReadsTheArmyOnlyRegionThreatAndTheRadiusKnob()
		{
			var quote = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.FightQuote.cs");
			Assert.That(quote, Does.Contain("internal bool FightQuoteOneOn => Info.FightQuoteOne && !IsTraitDisabled;"));
			Assert.That(quote, Does.Contain("threatProviders.MergedArmyThreatAt(cell)"), "the mobile remembered term is the army-only merge");
			Assert.That(quote, Does.Contain("var rememberedStatic = RememberedDefenceWithin(cell, radius);"), "the static remembered term is the defence records within the radius");
			Assert.That(quote, Does.Contain("var radius = System.Math.Clamp(Info.TeamLeadEngageScanCells, 2, 30);"), "one radius for the seen and remembered defence terms");
			Assert.That(quote, Does.Contain("World.Map.Clamp(World.Map.CellContaining(target))"), "a cell outside the map is clamped before the estimate");
			Assert.That(quote, Does.Contain("BotFightQuote.FightUnlocatedKnob"), "the unlocated share is the learned row");
			Assert.That(quote, Does.Not.Contain("RememberedEnemyThreatAt"), "the full threat sum is not read by the quote (addendum 03: no double count)");
		}

		[Test]
		public void TheProvidersAreReadInTheInitBesideTheThreatProviders()
		{
			var squad = Source("mods/CA/Traits/BotModules/SquadManagerBotModuleCA.cs");
			Assert.That(squad, Does.Contain("defenceProviders = self.Owner.PlayerActor.TraitsImplementing<IBotRememberedDefenceProvider>().ToArray();"));
			Assert.That(squad, Does.Contain("mobileStatic = self.Owner.PlayerActor.TraitsImplementing<IBotMobileStaticValues>().FirstOrDefault();"));
			Assert.That(squad, Does.Contain("enemyEstimates = self.Owner.PlayerActor.TraitsImplementing<IBotEnemyStrengthEstimate>().ToArray();"));
		}
	}
}
