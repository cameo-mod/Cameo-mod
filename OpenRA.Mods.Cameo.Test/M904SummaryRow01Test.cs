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
#if CAMEO_DEV_LOGGING
using OpenRA.Mods.Cameo.Traits.BotModules;
#endif

namespace OpenRA.Mods.Cameo.Test
{
	// M904-SUMMARY-ROW-01: the unit roll fractions are one summary row; a single type has a row only when it is held or not neutral.
	[TestFixture]
	public sealed class M904SummaryRow01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

#if CAMEO_DEV_LOGGING
		static LearnReadFamily Family() => new(LearnReadFamily.FractionPrefix);
		static string Key(int i) => LearnReadFamily.FractionPrefix + "type" + i;

		// The size of game 1: 1,475 listed types, all neutral.
		[Test]
		public void NeutralTypesTakeNoRowAtAll()
		{
			var f = Family();
			foreach (var tick in new[] { 802, 1052, 1302 })
				for (var i = 0; i < 1475; i++)
					Assert.That(f.Absorbs(Key(i), false, 1000, tick), Is.True);

			Assert.That(f.Types, Is.EqualTo(1475));
			Assert.That(f.Passes, Is.EqualTo(3));
			Assert.That(f.Reads, Is.EqualTo(4425));
			Assert.That(f.FirstTick, Is.EqualTo(802));
			Assert.That(f.LastTick, Is.EqualTo(1302));
			Assert.That(f.InTableTypes, Is.EqualTo(0));
			Assert.That(f.DifferingTypes, Is.EqualTo(0));
			Assert.That(f.OwnRows, Is.EqualTo(0));
			Assert.That(f.OwnRowsDropped, Is.EqualTo(0));
		}

		[Test]
		public void AnotherKnobIsNotCounted()
		{
			var f = Family();
			Assert.That(f.Absorbs("ub.roll.floor", false, 1000, 10), Is.False);
			Assert.That(f.Absorbs("ub.roll.fraction", false, 1000, 10), Is.False, "the family needs a type after the prefix");
			Assert.That(f.Passes, Is.EqualTo(0));
			Assert.That(f.Reads, Is.EqualTo(0));
		}

		[Test]
		public void AHeldOrDifferentTypeGetsItsRowAndKeepsIt()
		{
			var f = Family();
			Assert.That(f.Absorbs(Key(1), true, 1000, 10), Is.False, "held by the snapshot, value neutral");
			Assert.That(f.Absorbs(Key(2), true, 1200, 10), Is.False, "held, value not neutral");
			Assert.That(f.Absorbs(Key(3), false, 1000, 10), Is.True);
			Assert.That(f.InTableTypes, Is.EqualTo(2));
			Assert.That(f.DifferingTypes, Is.EqualTo(1));

			Assert.That(f.Absorbs(Key(2), false, 1000, 260), Is.False, "later neutral reads stay on the row, so it shows the change");
			Assert.That(f.Absorbs(Key(3), true, 900, 260), Is.False, "a type may start later");
			Assert.That(f.DifferingTypes, Is.EqualTo(2), "a type is counted once");
			Assert.That(f.OwnRows, Is.EqualTo(3));
			Assert.That(f.Types, Is.EqualTo(3));
			Assert.That(f.Passes, Is.EqualTo(2));
		}

		// A trained snapshot can hold every type. The family then takes half of the table and the numbers stay complete.
		[Test]
		public void AFullSnapshotLeavesRoomForTheOtherKnobs()
		{
			var f = Family();
			var rows = 0;
			for (var pass = 0; pass < 2; pass++)
			{
				rows = 0;
				for (var i = 0; i < 1475; i++)
					if (!f.Absorbs(Key(i), true, 1100, 10 + 250 * pass))
						rows++;
			}

			Assert.That(rows, Is.EqualTo(LearnReadFamily.OwnRowCap));
			Assert.That(f.OwnRows, Is.EqualTo(LearnReadFamily.OwnRowCap));
			Assert.That(f.OwnRowsDropped, Is.EqualTo(1475 - LearnReadFamily.OwnRowCap));
			Assert.That(f.InTableTypes, Is.EqualTo(1475));
			Assert.That(f.DifferingTypes, Is.EqualTo(1475));
			Assert.That(LearnAllBotModule.ReadNoteKeyCap - LearnReadFamily.OwnRowCap, Is.GreaterThanOrEqualTo(190), "room for the other knobs");
		}
#endif

		[Test]
		public void TheWiring()
		{
			var notes = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.ReadProofDev.cs");
			var absorbs = notes.IndexOf("if (fractionReads.Absorbs(knob, inTable, permille, tick))\n\t\t\t\treturn;", StringComparison.Ordinal);
			Assert.That(absorbs, Is.GreaterThan(0));
			Assert.That(absorbs, Is.LessThan(notes.IndexOf("if (!readNotes.TryGetValue(knob, out var note))", StringComparison.Ordinal)), "before the table");
			Assert.That(notes, Does.Contain("internal const int ReadNoteKeyCap = 512;"), "the cap stays");

			var family = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnReadFamilyDev.cs");
			Assert.That(family, Does.Contain("#if CAMEO_DEV_LOGGING\nusing System;"), "DEV only");
			Assert.That(family.TrimEnd(), Does.EndWith("#endif"));

			// The prefix must stay the key the unit builder really asks for.
			Assert.That(family, Does.Contain("FractionPrefix = \"ub.roll.fraction.\";"));
			Assert.That(Source("mods/CA/Traits/BotModules/BotModuleLogic/UnitRollTable.cs"), Does.Contain("FractionKey(string unit) => \"fraction.\" + unit;"));
			var builder = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			Assert.That(builder, Does.Contain("var key = UnitRollTable.FractionKey(unit.Key);\n\t\t\t\tknobs[i++] = (key, \"ub.roll.\" + key, unit.Value);"), "built once (ALLOC-BOT-REUSE-01 site 2)");
			Assert.That(builder, Does.Contain("TryResolvePermille(knob, out var permille)"), "asked at every pass");

			var writer = Source("mods/Cameo.Dev/LearnReadProofWriterDev.cs");
			Assert.That(writer, Does.Contain("if (phase == \"end\" && module.FractionReads.Passes > 0)\n\t\t\t\t\tWriteProof(FamilyRow(world, phase, seat, module.FractionReads));"));
			foreach (var field in new[] { "\"types\"", "\"passes\"", "\"in_table_types\"", "\"differing_types\"", "\"own_rows\"", "\"own_rows_dropped\"" })
				Assert.That(writer, Does.Contain(field), field);
		}
	}
}
