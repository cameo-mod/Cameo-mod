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
	// AIR-ROLES-01 (bomber part, Fable F1): with the bomber_no_opportunity switch on, bombers take no opportunity target and, with no
	// strategic target, the team returns to base once. Row off = the old generic opportunity fallback. Retreat sends the team home.
	[TestFixture]
	public sealed class AirRoles01Test02
	{
		const string Doctrine = "mods/CA/Traits/BotModules/Squads/States/AirDoctrineStatesCA.cs";
		const string Part = "mods/CA/Traits/BotModules/SquadManagerBotModuleCA.BomberRole.cs";
		const string InfoPart = "mods/CA/Traits/BotModules/SquadManagerBotModuleCAInfo.BomberRole.cs";
		const string Ablation = "mods/CA/Traits/BotModules/BotModuleLogic/AblationIds.BomberNoOpportunity.cs";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "tools", "tests", "fixtures", name)).Replace("\r\n", "\n");

		static int Count(string text, string needle) => text.Split(needle).Length - 1;

		static string BomberBody()
		{
			var doc = Source(Doctrine);
			var start = doc.IndexOf("class BomberIdleStateCA", StringComparison.Ordinal);
			var end = doc.IndexOf("static Actor FindBomberTarget", start, StringComparison.Ordinal);

			Assert.That(start, Is.GreaterThan(0));
			Assert.That(end, Is.GreaterThan(start));
			return doc.Substring(start, end - start);
		}

		[Test]
		public void TheOpportunityFallbackRunsOnlyWhenTheSwitchIsOff()
		{
			var body = BomberBody();

			Assert.That(Count(body, "FindDefenselessTarget"), Is.EqualTo(1), "one fallback call, in the row-off branch");
			Assert.That(body, Does.Contain("var noOpportunity = owner.SquadManager.BomberNoOpportunityOn;"));
			Assert.That(body, Does.Contain("if (!noOpportunity && target == null && owner.Units.Count >= owner.SquadManager.Info.BomberSquadMaxSize)\n\t\t\t\ttarget = FindDefenselessTarget(owner);"), "the old fallback line, gated off by the row");
		}

		[Test]
		public void TheBomberReturnsToBaseOnceWhenNoStrategicTargetOnlyWithTheSwitchOn()
		{
			var body = BomberBody();

			Assert.That(body, Does.Contain("bool returnedToPool;"));
			Assert.That(body, Does.Contain("if (noOpportunity && !returnedToPool)\n\t\t\t\t{\n\t\t\t\t\treturnedToPool = true;\n#if CAMEO_DEV_LOGGING\n\t\t\t\t\tReturning(owner);\n#endif\n\t\t\t\t\tRetreat(owner, flee: false, rearm: true, repair: true);"), "once per episode, DEV receipt before home, with the row on");
			Assert.That(body, Does.Contain("returnedToPool = false;"), "a found target starts a new episode");
			Assert.That(body, Does.Not.Contain("re-pools"), "N1: Retreat sends the team home; it does not re-pool it");
		}

		[Test]
		public void TheSwitchIsOffInTheInfoAndGatedByItsAblation()
		{
			var info = Source(InfoPart);
			var part = Source(Part);
			var ids = Source(Ablation);

			Assert.That(info, Does.Contain("public readonly bool BomberNoOpportunityOn = false;"), "off by default until armed in ai.yaml");
			Assert.That(part, Does.Contain("internal bool BomberNoOpportunityOn => Info.BomberNoOpportunityOn && !ablateBomberNoOpp.Off(Player, AblationIds.BomberNoOpportunity);"));
			Assert.That(ids, Does.Contain("public const string BomberNoOpportunity = \"bomber_no_opportunity\";"));
		}

		[Test]
		public void TheSwitchIsArmedInEverySixGenericBlock()
		{
			var ai = Fixture("mcv_deploy_ai.yaml");

			Assert.That(Count(ai, "BomberNoOpportunityOn: true"), Is.EqualTo(6), "the bomber_no_opportunity row arms the six generic personality blocks");
		}
	}
}
