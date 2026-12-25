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
	// ENGINEER-HANDOFF-FREE-STAMP-01 (row engineer_handoff_free_stamp_01): the transport availability stamp moves only when a craft became free.
	[TestFixture]
	public sealed class EngineerHandoffFreeStamp01Test
	{
		static string Frans() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", "mods/Fransbot/Traits/FransTransportCommanderBotModule.cs")).Replace("\r\n", "\n");

		[Test]
		public void OnlyARiseOfTheFreeCountMovesTheStamp()
		{
			var seen = 0;
			var gains = 0;
			Assert.That(FransFreeStamp.Gains(ref seen, ref gains, 0), Is.Zero, "nothing free: no move");
			Assert.That(FransFreeStamp.Gains(ref seen, ref gains, 1), Is.EqualTo(1), "a craft became free");
			Assert.That(FransFreeStamp.Gains(ref seen, ref gains, 1), Is.EqualTo(1), "unchanged");
			Assert.That(FransFreeStamp.Gains(ref seen, ref gains, 0), Is.EqualTo(1), "a craft became busy: no move");
			Assert.That(FransFreeStamp.Gains(ref seen, ref gains, 2), Is.EqualTo(2), "free again");
			Assert.That(seen, Is.EqualTo(2));
		}

		[Test]
		public void TheStampCountsOnlyCraftARunCouldTakeAndKeepsOneWalkPerTick()
		{
			var frans = Frans();
			var a = frans.IndexOf("int IBotCaptureTransportProvider.TransportAvailabilityVersion", StringComparison.Ordinal);
			Assert.That(a, Is.GreaterThan(0));
			var stamp = frans[a..frans.IndexOf("\n\t\t}\n", a, StringComparison.Ordinal)];
			Assert.That(stamp, Does.Contain("if (availabilityTick == world.WorldTick)\n\t\t\t\t\treturn availabilityVersion;"));
			Assert.That(stamp.Split("world.ActorsHavingTrait<Cargo>()").Length - 1, Is.EqualTo(1), "still one walk");
			Assert.That(stamp, Does.Contain("var freeOnly = Info.AvailabilityFreeCraft;"));
			Assert.That(stamp, Does.Contain("if (a.Owner == player && a.IsInWorld && !a.IsDead && (!freeOnly || AvailabilityFree(a, stampLeases)))\n\t\t\t\t\t\tcarriers++;"));
			Assert.That(stamp, Does.Contain("carriers = FransFreeStamp.Gains(ref availabilityFreeSeen, ref availabilityFreeGains, carriers);"));
			Assert.That(stamp, Does.Contain("var signature = (missions.Count, transportReservations.Count, carriers);\n\t\t\t\tif (freeOnly)\n\t\t\t\t\tsignature = (0, 0, carriers);"));

			Assert.That(frans, Does.Contain("public readonly bool AvailabilityFreeCraft = false;"));
			Assert.That(frans, Does.Contain("if (!IsConfiguredTransportType(a.Info.Name) || transportReservations.ContainsKey(a) || BotUnitLeases.IsClaimedByOther(leases, a, LeaseOwner))\n\t\t\t\treturn false;"));
			Assert.That(frans, Does.Contain("return cargo != null && !cargo.IsTraitDisabled && cargo.IsEmpty();"));
		}
	}
}
