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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Support;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>RICH-BANK-BEFORE-TECH-01 (row rich_bank_before_tech_01): build 4 game 4, six free yard slots from t7403 to t10542 and not one more factory.</summary>
	[TestFixture]
	public sealed class RichBankBeforeTech01Test
	{
		const string Logic = "mods/CA/Traits/BotModules/BotModuleLogic/";
		const BaseBuildStage Producer = BaseBuildStage.S8ProductionCycle;
		const BaseBuildStage Refinery = BaseBuildStage.S2ExpansionRefinery;
		const BaseBuildStage Tech = BaseBuildStage.S5CoreOnce;

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		sealed class Probe : IBaseBuildFeasibility
		{
			public string[] Blocked = [];
			public string NeedsPower;
			public string NotAdmitted;
			public string ClaimRefused;
			public readonly List<string> Asked = new();

			public bool StageAdmits(BaseBuildCandidate c) => c.Name != NotAdmitted;

			public bool Feasible(BaseBuildCandidate c, out string admitted)
			{
				Asked.Add(c.Name);
				admitted = c.Name == NeedsPower ? "plant" : c.Name;
				return !Blocked.Contains(c.Name);
			}

			public bool TryClaim(BaseBuildCandidate c, string admitted) => c.Name != ClaimRefused;
		}

		static BaseBuildSnapshot Slot(int bank, string tech, bool on = true) => new()
		{
			Bank = bank,
			ProdCapShort = true,
			RichProducers = ["airstrip", "hand"],
			RichBeforeTech = on,
			TechOffers = new List<TechOffer> { new(tech, -1, false) },
		};

		static BaseBuildPick Pick(BaseBuildSnapshot s, Probe probe = null) => BaseBuildPlanCA.Plan(s, probe ?? new Probe(), new MersenneTwister(1));

		// The six slots as logged. The fields at 56,41 (t8750), 57,28 (t10000) and 60,61 (t10500) were reached and had no refinery, so there the refinery stays first.
		[TestCase(7403, 11039, "communications", false)]
		[TestCase(7633, 13578, "communications", false)]
		[TestCase(8491, 16615, "temple", false)]
		[TestCase(8729, 17160, "temple", false)]
		[TestCase(8931, 17951, "temple", true)]
		[TestCase(10542, 14633, "templeprime", true)]
		public void GameFourGivesTheYardToAFactoryOrToTheRefineryOfAReachedField(int tick, int bank, string tech, bool fieldUnserved)
		{
			Assert.That(Pick(Slot(bank, tech, false)), Is.EqualTo(new BaseBuildPick(tech, Tech, tech, 1)), $"t{tick} as played: the tech turn");

			var s = Slot(bank, tech);
			s.RichRefinery = fieldUnserved ? "refinery" : null;
			Assert.That(Pick(s), Is.EqualTo(fieldUnserved ? new BaseBuildPick("refinery", Refinery, "refinery", 0) : new BaseBuildPick("airstrip", Producer, "airstrip", 0)), $"t{tick}");
			Assert.That(s.TechTests, Is.Zero, "the tech turn keeps its attempt ages");

			s = Slot(bank, tech);
			s.RichRefinery = fieldUnserved ? "refinery" : null;
			Assert.That(Pick(s, new Probe { Blocked = ["refinery"] }).Name, Is.EqualTo("airstrip"), $"t{tick}: a refinery that cannot start leaves the slot on the same visit");
		}

		[Test]
		public void TwoFactoriesThenOneTechBuilding()
		{
			var starts = 0;
			var picks = new List<string>();
			for (var slot = 0; slot < 7; slot++)
			{
				var s = Slot(15000, "temple");
				s.RichTechTurn = RichBankCA.TechTurn(starts);
				var pick = Pick(s);
				starts = RichBankCA.StartsSinceTech(starts, pick.Stage == Producer, pick.Stage == Tech);
				picks.Add(pick.Name);
			}

			Assert.That(picks, Is.EqualTo(new[] { "airstrip", "airstrip", "temple", "airstrip", "airstrip", "temple", "airstrip" }));
		}

		[Test]
		public void ARefineryOrAPlantDoesNotChangeTheCount()
		{
			Assert.That(RichBankCA.StartsSinceTech(1, false, false), Is.EqualTo(1));
			Assert.That(RichBankCA.StartsSinceTech(2, true, false), Is.EqualTo(2), "it does not grow while no tech building can start");
			Assert.That(RichBankCA.StartsSinceTech(2, false, true), Is.Zero);
			Assert.That(RichBankCA.TechTurn(1), Is.False);
			Assert.That(RichBankCA.TechTurn(2), Is.True);
		}

		[Test]
		public void AFactoryThatCannotStartWithholdsNothing()
		{
			var probe = new Probe { Blocked = ["airstrip"], ClaimRefused = "hand" };
			Assert.That(Pick(Slot(15000, "temple"), probe), Is.EqualTo(new BaseBuildPick("temple", Tech, "temple", 1)), "the tech turn on the same visit, with its full test budget");
			Assert.That(probe.Asked, Is.EqualTo(new[] { "airstrip", "hand", "temple" }));

			Assert.That(Pick(Slot(15000, "temple"), new Probe { NotAdmitted = "airstrip" }).Name, Is.EqualTo("hand"));
		}

		[Test]
		public void ATechTurnThatCannotStartLeavesTheSlotToTheFactory()
		{
			var s = Slot(15000, "temple");
			s.RichTechTurn = true;
			var probe = new Probe { Blocked = ["temple"] };
			Assert.That(Pick(s, probe), Is.EqualTo(new BaseBuildPick("airstrip", Producer, "airstrip", 1)));
			Assert.That(probe.Asked, Is.EqualTo(new[] { "temple", "airstrip" }));

			s = Slot(15000, "temple");
			s.RichTechTurn = true;
			s.TechOffers = null;
			Assert.That(Pick(s).Name, Is.EqualTo("airstrip"), "no tech building is left");
		}

		[Test]
		public void NeededPowerAndTheRefineryStayFirst()
		{
			var s = Slot(15000, "temple");
			s.HasPowerManager = true;
			s.ExcessPower = 10;
			s.PowerMargin = 50;
			s.PowerType = "plant";
			s.PowerTypeAmount = 100;
			s.RichRefinery = "refinery";
			Assert.That(Pick(s), Is.EqualTo(new BaseBuildPick("plant", BaseBuildStage.S1Power, "plant", 0)));

			var probe = new Probe { Blocked = ["plant", "refinery", "airstrip", "hand", "temple"] };
			s.StageSource = stage => stage == Refinery ? ["refinery"] : stage == Producer ? ["airstrip", "hand"] : null;
			Assert.That(Pick(s, probe).IsNone, Is.True);
			Assert.That(probe.Asked, Is.EqualTo(new[] { "plant", "refinery", "airstrip", "hand", "temple" }), "no type is tested twice");

			Assert.That(Pick(Slot(15000, "temple"), new Probe { NeedsPower = "airstrip" }), Is.EqualTo(new BaseBuildPick("plant", Producer, "airstrip", 0)), "A5: the plant for the factory");
		}

		[Test]
		public void ThePlantInTheRefinerysPlaceStaysOpenForLaterStages()
		{
			var s = Slot(15000, "temple");
			s.TechOffers = null;
			s.RichRefinery = "plant";
			s.RichRefineryIsPlant = true;
			s.StageSource = stage => stage == Refinery ? ["plant"] : null;
			var probe = new Probe { Blocked = ["plant", "airstrip", "hand"] };
			Pick(s, probe);
			Assert.That(probe.Asked, Is.EqualTo(new[] { "plant", "airstrip", "hand", "plant" }));
		}

		[Test]
		public void ALostTypeWaitsForNoTechTurn()
		{
			static BaseBuildSnapshot Lost()
			{
				var s = Slot(15000, "temple");
				s.RichProducers = ["hand", "airstrip"];
				s.LostProducers = ["hand"];
				s.RichTechTurn = true;
				s.RichRefinery = "refinery";
				s.McvNeed = "depot";
				return s;
			}

			Assert.That(Pick(Lost()), Is.EqualTo(new BaseBuildPick("hand", Producer, "hand", 0)), "ahead of the MCV prerequisite, a second refinery and the tech turn");

			var probe = new Probe { Blocked = ["hand", "depot", "refinery", "temple"] };
			Assert.That(Pick(Lost(), probe).Name, Is.EqualTo("airstrip"));
			Assert.That(probe.Asked, Is.EqualTo(new[] { "hand", "depot", "refinery", "temple", "airstrip" }), "the other wants keep the tech turn's slot");

			var dark = Lost();
			dark.HasPowerManager = true;
			dark.PowerMargin = 50;
			dark.PowerType = "plant";
			dark.PowerTypeAmount = 100;
			Assert.That(Pick(dark).Name, Is.EqualTo("plant"), "not ahead of needed power");
		}

		[Test]
		public void UnderACoreAttackOnlyALostTypeHasTheEarlyPlace()
		{
			var s = Slot(15000, "temple");
			s.TechOffers = null;
			s.RichProducers = ["hand", "airstrip"];
			s.LostProducers = ["hand"];
			s.RichLostOnly = true;
			Assert.That(Pick(s).Name, Is.EqualTo("hand"));

			var probe = new Probe { Blocked = ["hand"] };
			Assert.That(Pick(s, probe).IsNone, Is.True);
			Assert.That(probe.Asked, Is.EqualTo(new[] { "hand" }));
		}

		[Test]
		public void TheMcvPrerequisiteStaysAheadAndTheRowOffIsTheOldOrder()
		{
			var s = Slot(15000, "temple");
			s.McvNeed = "depot";
			Assert.That(Pick(s).Name, Is.EqualTo("depot"));

			s = Slot(15000, "temple");
			s.RichProducers = null;
			Assert.That(Pick(s).Name, Is.EqualTo("temple"), "the shortage ended: nothing is wanted");

			var probe = new Probe { Blocked = ["temple"] };
			Pick(Slot(15000, "temple", false), probe);
			Assert.That(probe.Asked, Is.EqualTo(new[] { "temple" }));
		}

		[Test]
		public void OnePlaceOnlyAndEveryStartIsCountedAfterItsOrder()
		{
			var plan = Source(Logic + "BaseBuildPlanCA.cs");
			var ahead = plan.IndexOf("if (RichFirst(snapshot, feasibility, refusals, RichTurn.BeforeTech, tests, ref failed) is { } richAhead)", StringComparison.Ordinal);
			var tech = plan.IndexOf("if (snapshot.TechOffers != null)", StringComparison.Ordinal);
			var behind = plan.IndexOf("if (RichFirst(snapshot, feasibility, refusals, RichTurn.AfterTech, tests, ref failed) is { } richBehind)", StringComparison.Ordinal);
			Assert.That(ahead, Is.GreaterThan(plan.IndexOf("snapshot.McvNeedAhead : snapshot.McvNeed", StringComparison.Ordinal)));
			Assert.That(tech, Is.GreaterThan(ahead));
			Assert.That(behind, Is.GreaterThan(tech));

			var pipeline = Source(Logic + "BaseBuilderQueueManagerCA.Pipeline01.cs");
			Assert.That(pipeline, Does.Contain("PrepareTechTurn(queue, snapshot, buildable, power);\n\t\t\tRichBeforeTechPrepare(queue, snapshot, buildable, power, law);"));
			Assert.That(pipeline.IndexOf("RichBankUpdate(s, queue, buildable, law);", StringComparison.Ordinal), Is.GreaterThan(0), "the wants are named in the snapshot, before the tech turn");
			Assert.That(pipeline.IndexOf("RichBeforeTechStarted(snapshot, item.Name, pickStage, pickCandidate);", StringComparison.Ordinal),
				Is.GreaterThan(pipeline.IndexOf("if (!AdmitPlanned(bot, queue, item, pickStage,", StringComparison.Ordinal)));

			var glue = Source(Logic + "BaseBuilderQueueManagerCA.RichBankBeforeTech01.cs");
			Assert.That(glue, Does.Contain("if (s.RichLostOnly && s.LostProducers == null)\n\t\t\t\treturn;"));
			Assert.That(glue, Does.Contain("RefineryAheadOfPrerequisite(queue, buildable, power, s, out var due)"), "the shared rule of S2");
		}

		[Test]
		public void TheRowIsOffInCodeAndArmedOnce()
		{
			Assert.That(AblationIds.RichBankBeforeTech01, Is.EqualTo("rich_bank_before_tech_01"));
			Assert.That(new BaseBuilderBotModuleCAInfo().RichBankBeforeTech, Is.False);
			var ai = Source("packaging/ai.yaml");
			Assert.That(ai.Split("\n\t\tRichBankBeforeTech: true\n").Length - 1, Is.EqualTo(1));
			Assert.That(ai, Does.Contain("\n\t\tRichBankProduction: true\n"), "it needs the wants of that row");
		}
	}
}
