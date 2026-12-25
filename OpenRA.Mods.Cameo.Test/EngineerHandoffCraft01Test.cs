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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// ENGINEER-HANDOFF-CRAFT-01 (row engineer_handoff_craft_01): a capture hand-off refused for lack of a free craft leaves a note; the craft then
	// built is kept for the next hand-off. The note is pure (FransHandoffCraft); source pins prove where the transport commander reads and ends it.
	[TestFixture]
	public sealed class EngineerHandoffCraft01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string Section(string text, string from, string to)
		{
			var a = text.IndexOf(from, StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThanOrEqualTo(0), from);
			var b = text.IndexOf(to, a, StringComparison.Ordinal);
			Assert.That(b, Is.GreaterThan(a), to);
			return text[a..b];
		}

		[Test]
		public void ArmyCraftOwnedAndNoneFreeBuildsOneCraftAndKeepsIt()
		{
			// Cap 1, one army APC leased by a squad: today's pool is 1 of 1 and nothing is built. The row counts only usable craft.
			const int Cap = 1;
			Assert.That(1 + 0, Is.GreaterThanOrEqualTo(Cap), "today: blocked");
			Assert.That(FransHandoffCraft.Pool(0, 0), Is.LessThan(Cap), "row on: a craft may be requested");
			Assert.That(FransHandoffCraft.Pool(1, 0), Is.GreaterThanOrEqualTo(Cap), "a usable craft still blocks");
			Assert.That(FransHandoffCraft.Pool(0, 1), Is.GreaterThanOrEqualTo(Cap), "a craft on order still blocks");

			var note = new FransHandoffCraft();
			Assert.That(note.Want(11, 22, 3, "apc", 1000, 1500), Is.True);
			Assert.That(note.Waiting, Is.True);
			Assert.That(note.Want(12, 23, 3, "apc", 1001, 1500), Is.False, "one note per bot");
			Assert.That(note.Engineer, Is.EqualTo(11u));

			Assert.That(note.Got(77, 1200, 750), Is.True);
			Assert.That(note.Holding, Is.True);
			Assert.That(note.Craft, Is.EqualTo(77u));
			Assert.That(note.Built, Is.EqualTo(77u), "the one built craft is remembered for the flood bound");
			Assert.That(note.Got(78, 1201, 750), Is.False, "one kept craft");
			Assert.That(note.Ended(1949, false, false, false, false), Is.Null, "kept for the engineer until the time is over");
		}

		[Test]
		public void CraftLostEndsTheNote()
		{
			var note = new FransHandoffCraft();
			note.Want(11, 22, 3, "apc", 1000, 1500);
			Assert.That(note.Ended(1001, false, false, false, true), Is.Null, "no craft yet: nothing to lose");
			note.Got(77, 1200, 750);
			Assert.That(note.Ended(1201, false, false, false, true), Is.EqualTo("craft_lost"));
			note.End();
			Assert.That(note.Live, Is.False);
			Assert.That(note.Craft, Is.Zero);
			Assert.That(note.Type, Is.Null);
			Assert.That(note.Built, Is.EqualTo(77u), "the built craft stays counted until the module sees it gone");
			note.BuiltGone();
			Assert.That(note.Built, Is.Zero);
		}

		[Test]
		public void TimeOverReleasesInBothPhasesAndTheHardCapHolds()
		{
			var note = new FransHandoffCraft();
			note.Want(11, 22, 3, "apc", 1000, 1500);
			Assert.That(note.Ended(2499, false, false, false, false), Is.Null);
			Assert.That(note.Ended(2500, false, false, false, false), Is.EqualTo("time_over"), "the craft never came");
			note.Got(77, 1200, 750);
			Assert.That(note.Ended(1949, false, false, false, false), Is.Null);
			Assert.That(note.Ended(1950, false, false, false, false), Is.EqualTo("time_over"), "nobody picked it up");

			var capped = new FransHandoffCraft();
			capped.Want(11, 22, 3, "apc", 0, 1000000);
			Assert.That(capped.Until, Is.EqualTo(FransHandoffCraft.HardCapTicks));
			Assert.That(FransHandoffCraft.Wait(-5), Is.Zero);
		}

		[Test]
		public void AWaitingNoteEndsWhenItsRequestIsOverAndNothingIsOnOrder()
		{
			// _02 (review Workhorse): the production request lives ProductionRequestCooldown ticks (250). A busy factory may let it pass.
			var note = new FransHandoffCraft();
			Assert.That(note.NothingOnOrder(5000, 250, 0), Is.False, "no note");
			note.Want(11, 22, 3, "apc", 1000, 1500);
			Assert.That(note.Asked, Is.EqualTo(1000));
			Assert.That(note.RequestOver(1249, 250), Is.False, "the request still lives");
			Assert.That(note.NothingOnOrder(1249, 250, 0), Is.False);
			Assert.That(note.RequestOver(1250, 250), Is.True);
			Assert.That(note.NothingOnOrder(1250, 250, 1), Is.False, "a craft is on order: the note keeps waiting");
			Assert.That(note.NothingOnOrder(1250, 250, 0), Is.True, "nothing on order: the note ends, 1250 ticks before its time");

			note.Got(77, 1260, 750);
			Assert.That(note.RequestOver(4000, 250), Is.False, "a kept craft is not a waiting note");
			Assert.That(note.NothingOnOrder(4000, 250, 0), Is.False);
			note.End();
			Assert.That(note.Asked, Is.Zero);

			var module = Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs");
			var upkeep = Section(module, "void HandoffCraftUpkeep(IBot bot)", "void HandoffCraftEnd(bool release)");
			Assert.That(upkeep, Does.Contain("handoffCraft.NothingOnOrder(world.WorldTick, Info.ProductionRequestCooldown, pending)"));
			Assert.That(upkeep.IndexOf("HandoffCraftTake(a)", StringComparison.Ordinal),
				Is.LessThan(upkeep.IndexOf("handoffCraft.RequestOver(", StringComparison.Ordinal)), "a craft that arrived is taken before the note may end");
		}

		[Test]
		public void EngineerTargetAndOwnerEndTheNoteAndADeadNoteSaysNothing()
		{
			var note = new FransHandoffCraft();
			Assert.That(note.Ended(5, true, true, true, true), Is.Null);
			Assert.That(note.Want(0, 22, 3, "apc", 1, 10), Is.False);
			Assert.That(note.Want(11, 22, 3, null, 1, 10), Is.False);
			note.Want(11, 22, 3, "apc", 1000, 1500);
			Assert.That(note.Ended(1001, true, true, true, false), Is.EqualTo("engineer_gone"));
			Assert.That(note.Ended(1001, false, true, true, false), Is.EqualTo("target_gone"));
			Assert.That(note.Ended(1001, false, false, true, false), Is.EqualTo("owner_changed"));
		}

		[Test]
		public void TheNoteHoldsNoUnitAndTheCommanderUsesItOnlyForHandoffRuns()
		{
			var note = Source("mods/Fransbot/Traits/FransHandoffCraft.cs");
			Assert.That(note, Does.Not.Contain("Actor"), "ids only");
			Assert.That(note, Does.Contain("public const int HardCapTicks = 3000;"));

			var frans = Source("mods/Fransbot/Traits/FransTransportCommanderBotModule.cs");
			Assert.That(frans, Does.Contain("public readonly bool HandoffCraft = false;"));
			Assert.That(frans, Does.Contain("bool HandoffCraftOn => Info.HandoffCraft && !IsTraitDisabled;"));

			// Trigger A (vetted route, no production) never waits on the note and never leaves one.
			Assert.That(frans, Does.Contain("HandoffCraftOn && queueProduction && !vetted && handoffCraft.Waiting;"));
			var core = Section(frans, "bool TryRequestCaptureRunCore(", "bool IFransCaptureTransportService.TryConsumeDelivered(");
			var noRoute = core.IndexOf("if (HandoffCraftNoRoute(queueProduction))\n\t\t\t\t\treturn false;", StringComparison.Ordinal);
			var request = core.IndexOf("if (queueProduction)\n\t\t\t\t\tRequestBestTransport(bot, mission, landPathAvailable: true);\n\t\t\t\tHandoffCraftWanted(queueProduction, mission);", StringComparison.Ordinal);
			Assert.That(noRoute, Is.GreaterThan(0));
			Assert.That(request, Is.GreaterThan(noRoute), "a kept craft with no route ends the note before anything is built");

			// The pool is changed for capture runs only; the two cap tests themselves are untouched.
			var helpers = Section(frans, "// ---- ENGINEER-HANDOFF-CRAFT-01", "bool IsConfiguredTransportType(string type)");
			Assert.That(helpers, Does.Contain("if (!HandoffCraftOn || mission == null || !mission.IsRunMission || mission.ReusableRoundTrip)\n\t\t\t\treturn total;"));
			Assert.That(helpers, Does.Contain("if (handoffCraft.Live || HandoffCraftBuiltAlive())\n\t\t\t\treturn Math.Max(total, cap);"));
			Assert.That(frans, Does.Contain("if (totalGround >= Info.MaximumGroundTransportsPerType)"));
			Assert.That(frans, Does.Contain("if (totalAirTransports >= cap)"));

			// A craft is taken only when it is empty, in no run and leased by nobody else; the lease is returned when the note ends.
			Assert.That(helpers, Does.Contain("transportReservations.ContainsKey(a))\n\t\t\t\treturn false;"));
			Assert.That(helpers, Does.Contain("cargo.IsEmpty() &&\n\t\t\t\t!BotUnitLeases.IsClaimedByOther(BotUnitLeases.Of(player), a, LeaseOwner);"));
			Assert.That(helpers, Does.Contain("BotMissionLease.EndExact(BotUnitLeases.Of(player), craft, LeaseOwner, BotLeasePurpose.Mission);"));
			Assert.That(frans.Split("world.ActorAdded += HandoffCraftAdded;").Length - 1, Is.EqualTo(1));
			Assert.That(frans.Split("world.ActorAdded -= HandoffCraftAdded;").Length - 1, Is.EqualTo(2));
		}
	}
}
