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
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class UnitKeepTypes01Test
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static List<int> Fill(int[] shares, long[] grades, int keep, bool[] air = null)
		{
			var result = new List<int>();
			KeepTypesCA.Fill(shares, grades, air ?? new bool[shares.Length], keep, result);
			return result;
		}

		[TestCase(0, 1000, 0)]
		[TestCase(500, 1000, 500)]
		[TestCase(1000, 1000, 1000)]
		[TestCase(1000, 0, 0)]
		public void AShareIsTheMoneyAgainstTheMostInvestedType(long value, long best, int share)
		{
			Assert.That(KeepTypesCA.Share(value, best), Is.EqualTo(share));
		}

		[Test]
		public void WithNoSeenEnemyTheHeldTypesGetTheirShareOfTheExtra()
		{
			Assert.That(Fill([1000, 500, 0], [100, 100, 100], 120), Is.EqualTo(new[] { 120, 110, 100 }));
		}

		[TestCase(100, 100)]
		[TestCase(0, 100)]
		[TestCase(500, 150)]
		public void TheLearnedValueIsClampedAndOneHundredIsNeutral(int keep, int expected)
		{
			Assert.That(Fill([1000, 0], [100, 100], keep)[0], Is.EqualTo(expected));
		}

		[Test]
		public void ABetterCounterNeverHasALowerPercent()
		{
			int[] shares = [1000, 0, 300, 0, 700];
			long[][] orders = [[2, 9, 5, 4, 1], [1, 2, 3, 4, 5], [5, 4, 3, 2, 1], [3, 3, 1, 1, 3], [0, 0, 0, 0, 1]];
			foreach (var grades in orders)
				for (var mask = 0; mask < 32; mask++)
				{
					var air = new bool[5];
					for (var i = 0; i < 5; i++)
						air[i] = (mask >> i & 1) != 0;

					var pct = Fill(shares, grades, 150, air);
					for (var i = 0; i < 5; i++)
						for (var j = 0; j < 5; j++)
							if (grades[i] > grades[j])
								Assert.That(pct[i], Is.GreaterThanOrEqualTo(pct[j]), $"mask {mask}: {i} answers better than {j}");
				}

			Assert.That(Fill(shares, orders[0], 150)[4], Is.EqualTo(135), "a held type below them keeps only its own share");
		}

		[Test]
		public void AGradeAboveAnAntiAirAnswerGetsAtLeastItsPercent()
		{
			Assert.That(Fill([0, 0, 1000], [1, 2, 3], 120, [true, false, false]), Is.EqualTo(new[] { 120, 120, 120 }));
		}

		[Test]
		public void AntiAirAgainstSeenAircraftIsNeverLowered()
		{
			var pct = Fill([1000, 0, 0], [5, 9, 1], 120, [false, false, true]);
			Assert.That(pct, Is.EqualTo(new[] { 120, 120, 120 }));
		}

		[Test]
		public void TheExtraIsSmallerThanTheCounterWeight()
		{
			var most = Fill([1000, 0], [100, 100], 500)[0];
			Assert.That(most * CounterMixCA.Factor(0, 10, 200), Is.LessThan(100 * 100), "a full keep never lifts the worst counter to the best one");
		}

		[Test]
		public void TheBiasIsAppliedAfterTheCounterAndBeforeTheOneDraw()
		{
			var u = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.cs");
			var counter = u.IndexOf("ApplyCounterMix(queue, pool, roles, counterPcts,", StringComparison.Ordinal);
			var keep = u.IndexOf("ApplyKeepTypes(queue, pool, roles, biases, counterPcts, counterMixRead);", StringComparison.Ordinal);
			var draw = u.IndexOf("UnitPickArbiter.Decide(fractions, biases, counterPcts,", StringComparison.Ordinal);
			Assert.That(counter, Is.GreaterThan(0));
			Assert.That(keep, Is.GreaterThan(counter));
			Assert.That(draw, Is.GreaterThan(keep));

			var row = Source("mods/CA/Traits/BotModules/UnitBuilderBotModuleCA.KeepTypes01.cs");
			Assert.That(row, Does.Not.Contain("BotRng").And.Not.Contain("Random"), "no extra random draw");
			Assert.That(row, Does.Not.Contain("pool.Remove"), "a weight, never a limit");
		}
	}
}
