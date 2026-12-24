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
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// Rank 344 extends the existing EconHeadroom01Test and LearnReadProofL3Test fixtures.
	[TestFixture]
	public sealed class EconHeadroomGrace02Test
	{
		sealed class Knobs : IBotLearnedKnobs, IBotLearnShiftedReadNotes
		{
			public int? Factor;
			public int WindowFactor = 1000;
			public int GraceReads;
			public int WindowReads;
			public int Notes;
			public (int Prior, int Min, int Max, int Value, bool Hit, int Shift) Last;

			public bool TryResolvePermille(string knob, out int permille)
			{
				if (knob == EconStateCA.WindowKnob)
				{
					WindowReads++;
					permille = WindowFactor;
					return true;
				}

				Assert.That(knob, Is.EqualTo(EconStateCA.HeadroomGraceKnob));
				GraceReads++;
				permille = Factor ?? 1000;
				return Factor.HasValue;
			}

			public void NoteResolved(string knob, int prior, int min, int max, int value, bool clampHit)
			{
				Assert.That(knob, Is.EqualTo(EconStateCA.WindowKnob));
			}

			public void NoteShiftedResolved(string knob, int prior, int min, int max, int value, bool clampHit, int shift)
			{
				Assert.That(knob, Is.EqualTo(EconStateCA.HeadroomGraceKnob));
				Notes++;
				Last = (prior, min, max, value, clampHit, shift);
			}
		}

		static EconStateCA.Policy Read(Knobs knobs)
		{
			var b = new BaseBuilderBotModuleCAInfo();
			var window = RefineryLearn.Resolve(knobs, EconStateCA.WindowKnob, b.EconWindowTicks, EconStateCA.MinWindow, EconStateCA.MaxWindow);
			var grace = RefineryLearn.ResolveHeadroomGrace(knobs, b.EconHeadroomGraceTicks, b.EconWindowTicks);
			return new EconStateCA.Policy(window, 250, 1500, 250, 250, 300, 900, 4500, 1250, 1000, 1000, grace).Clamped();
		}

		[TestCase(int.MinValue, 0, true)]
		[TestCase(0, 0, true)]
		[TestCase(961, 0, true)]
		[TestCase(1000, 0, false)]
		[TestCase(1001, 1, false)]
		[TestCase(1041, 31, false)]
		[TestCase(2000, 750, false)]
		[TestCase(2001, 751, false)]
		[TestCase(2200, 900, false)]
		[TestCase(4999, 2999, false)]
		[TestCase(5000, 3000, false)]
		[TestCase(5001, 3000, true)]
		[TestCase(int.MaxValue, 3000, true)]
		public void GraceHasExactEndpointsAndOneNativeProof(int factor, int expected, bool hit)
		{
			var knobs = new Knobs { Factor = factor };
			var p = Read(knobs);
			Assert.That(p.HeadroomGraceTicks, Is.EqualTo(expected));
			Assert.That(knobs.GraceReads, Is.EqualTo(1));
			Assert.That(knobs.WindowReads, Is.EqualTo(1));
#if CAMEO_DEV_LOGGING
			Assert.That(knobs.Notes, Is.EqualTo(1));
			Assert.That(knobs.Last, Is.EqualTo((0, 0, 3000, expected, hit, 750)));
#else
			Assert.That(knobs.Notes, Is.Zero);
#endif
		}

		[Test]
		public void MissingAndNeutralKeepTheNativePriorAndConfiguredBounds()
		{
			var info = new BaseBuilderBotModuleCAInfo();
			Assert.That(info.EconWindowTicks, Is.EqualTo(750));
			Assert.That(info.EconHeadroomGraceTicks, Is.Zero);
			Assert.That(Read(null).HeadroomGraceTicks, Is.Zero);
			var missing = new Knobs();
			Assert.That(RefineryLearn.ResolveHeadroomGrace(missing, 90, 750), Is.EqualTo(90));
			Assert.That(RefineryLearn.ResolveHeadroomGrace(new Knobs { Factor = 1000 }, 90, 750), Is.EqualTo(90));
			Assert.That(RefineryLearn.ResolveHeadroomGrace(new Knobs { Factor = 2000 }, 90, 750), Is.EqualTo(930));
			Assert.That(RefineryLearn.ResolveHeadroomGrace(null, int.MaxValue, 750), Is.EqualTo(3000));
			Assert.That(RefineryLearn.ResolveHeadroomGrace(new Knobs { Factor = 2200 }, -1, 0), Is.EqualTo(300));
			Assert.That(RefineryLearn.ResolveHeadroomGrace(new Knobs { Factor = 1500 }, 0, int.MaxValue), Is.EqualTo(1500));
#if CAMEO_DEV_LOGGING
			Assert.That(missing.Notes, Is.EqualTo(1));
			Assert.That(missing.Last, Is.EqualTo((90, 0, 3000, 90, false, 750)));
#endif
		}

		[TestCase(333, 250)]
		[TestCase(1000, 750)]
		[TestCase(4000, 3000)]
		public void AWindowStepCannotMoveGrace(int windowFactor, int window)
		{
			var p = Read(new Knobs { Factor = 2200, WindowFactor = windowFactor });
			Assert.That(p.WindowTicks, Is.EqualTo(window));
			Assert.That(p.HeadroomGraceTicks, Is.EqualTo(900));
			var reading = new EconStateCA.Reading(window <= 900, 0, 2000, true, window <= 900 ? window : 0, 6000, 1500);
			Assert.That(EconStateCA.HeadroomOpens(p, reading, 900), Is.EqualTo(window <= 900));
		}

		[Test]
		public void ALongerGraceDefersAnOtherwiseEligibleOpening()
		{
			var initial = new EconStateCA.Result(EconState.Balanced, -1, null);
			var ready = new EconStateCA.Reading(true, 0, 2000, true, 750, 6000, 1500);
			var knobs = new Knobs { Factor = 2200 };
			var delayed = Read(knobs);
			var neutral = Read(null);
			Assert.That(EconStateCA.Step(initial, neutral, ready, 750).Reason, Is.EqualTo(EconStateCA.HeadroomReason));
			Assert.That(EconStateCA.Step(initial, delayed, ready, 750), Is.EqualTo(initial));
			Assert.That(EconStateCA.Step(initial, delayed, ready, 899), Is.EqualTo(initial));
			Assert.That(EconStateCA.Step(initial, delayed, ready, 900).Reason, Is.EqualTo(EconStateCA.HeadroomReason));
			knobs.Factor = 2000;
			Assert.That(EconStateCA.HeadroomOpens(Read(knobs), ready, 750), Is.True);
			Assert.That(EconStateCA.HeadroomOpens(neutral, ready with { FullWindow = false }, 750), Is.False);
			Assert.That(EconStateCA.HeadroomOpens(neutral, ready with { AllQueuesBusy = false }, 750), Is.False);
			Assert.That(EconStateCA.HeadroomOpens(neutral, ready with { HeadroomSupply = 0 }, 750), Is.False);
			Assert.That(EconStateCA.HeadroomOpens(neutral with { HeadroomEnterPermille = 0 }, ready, 750), Is.False);
		}

		[Test]
		public void TheReaderUsesTheConfiguredWindowAndTheDevWriterNamesTheShift()
		{
			var root = Path.Combine(AppContext.BaseDirectory, "source", "mods");
			var glue = File.ReadAllText(Path.Combine(root, "CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.EconState01.cs"));
			Assert.That(glue, Does.Contain("RefineryLearn.ResolveHeadroomGrace(econKnobs, b.EconHeadroomGraceTicks, b.EconWindowTicks)"));
			Assert.That(glue, Does.Not.Contain("RefineryLearn.Resolve(econKnobs, EconStateCA.HeadroomGraceKnob"));
			var notes = File.ReadAllText(Path.Combine(root, "Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.ReadProofDev.cs"));
			Assert.That(notes, Does.Contain("note.PriorShift = shift;"));
			var writer = File.ReadAllText(Path.Combine(root, "Cameo.Dev/LearnReadProofWriterDev.cs"));
			Assert.That(writer, Does.Contain("AiMatchLogWriter.AppendNumber(b, \"prior_shift\", note.PriorShift);"));
		}
	}
}
