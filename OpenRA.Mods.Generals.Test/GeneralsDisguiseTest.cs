#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>The Bomb Truck's disguise: who is fooled, the change and the reveal, and the drawing fallbacks.</summary>
	[TestFixture]
	public sealed class GeneralsDisguiseTest
	{
		static System.Func<string, bool> Has(params string[] sequences) => new HashSet<string>(sequences).Contains;

		static int SwapTick(GeneralsDisguiseChange<string> change)
		{
			for (var tick = 1; change.Active; tick++)
				if (change.Tick())
					return tick;

			return 0;
		}

		[Test]
		public void OnlyAnActiveEnemyIsFooled()
		{
			Assert.That(GeneralsDisguiseRules.ViewerIsFooled(true, false, false), Is.True, "enemy");
			Assert.That(GeneralsDisguiseRules.ViewerIsFooled(true, false, true), Is.False, "owner or ally");
			Assert.That(GeneralsDisguiseRules.ViewerIsFooled(false, false, false), Is.False, "spectator or replay");
			Assert.That(GeneralsDisguiseRules.ViewerIsFooled(true, true, false), Is.False, "defeated player watching");
		}

		[Test]
		public void TheLookSwapsHalfWayAndOnce()
		{
			var change = new GeneralsDisguiseChange<string>();
			change.Start("tank", 60);
			Assert.That(SwapTick(change), Is.EqualTo(30), "the change");
			var after = 0;
			while (change.Active)
				after += change.Tick() ? 1 : 0;

			Assert.That(after, Is.Zero);
			Assert.That(change.Left, Is.Zero);

			change.Start(null, 30);
			Assert.That(change.Revealing, Is.True);
			Assert.That(SwapTick(change), Is.EqualTo(15), "the reveal");

			change.Start("tank", 1);
			Assert.That(SwapTick(change), Is.EqualTo(1));
			change.Start("tank", 5);
			Assert.That(SwapTick(change), Is.EqualTo(3), "an odd number swaps once half has passed");
		}

		[Test]
		public void ThePictureFadesOutAndBackIn()
		{
			var change = new GeneralsDisguiseChange<string>();
			Assert.That(change.Opacity, Is.EqualTo(1f), "idle");
			change.Start("tank", 4);
			var seen = new List<float>();
			while (change.Active)
			{
				seen.Add(change.Opacity);
				change.Tick();
			}

			seen.Add(change.Opacity);
			Assert.That(seen, Is.EqualTo(new[] { 1f, 0.5f, 0f, 0.5f, 1f }));
		}

		[Test]
		public void ACancelledChangeLeavesNothing()
		{
			var change = new GeneralsDisguiseChange<string>();
			change.Start("tank", 4);
			change.Tick();
			change.Cancel();
			Assert.That(change.Active, Is.False);
			Assert.That(change.Revealing, Is.False);
			Assert.That(change.Tick(), Is.False);
			Assert.That(change.Opacity, Is.EqualTo(1f));
		}

		[Test]
		public void ASecondOrderCopiesTheNewTargetAndStartsOver()
		{
			var change = new GeneralsDisguiseChange<string>();
			change.Start("tank", 4);
			change.Tick();
			change.Start("jeep", 4);
			Assert.That(SwapTick(change), Is.EqualTo(2));
			Assert.That(change.Target, Is.EqualTo("jeep"));
		}

		[Test]
		public void AircraftAndBoatsAreNotCopied()
		{
			var boats = new HashSet<string> { "naval", "lcraft" };
			Assert.That(GeneralsDisguiseRules.CopyAllowed(false, "tracked", boats), Is.True);
			Assert.That(GeneralsDisguiseRules.CopyAllowed(false, "hover", boats), Is.True);
			Assert.That(GeneralsDisguiseRules.CopyAllowed(false, null, boats), Is.True, "no Mobile");
			Assert.That(GeneralsDisguiseRules.CopyAllowed(true, null, boats), Is.False);
			Assert.That(GeneralsDisguiseRules.CopyAllowed(false, "naval", boats), Is.False);
		}

		[Test]
		public void TheRevealDistanceIsInclusive()
		{
			Assert.That(GeneralsDisguiseRules.ShouldReveal(3470L * 3470, 3470), Is.True);
			Assert.That(GeneralsDisguiseRules.ShouldReveal(3471L * 3471, 3470), Is.False);
			Assert.That(GeneralsDisguiseRules.ShouldReveal(0, 3470), Is.True);
		}

		[Test]
		public void AnUncoveredTruckPutsTheSameCopyOnAgainOnceItIsClear()
		{
			var memory = new GeneralsDisguiseMemory<string>();
			Assert.That(memory.Tick(false, 25), Is.Null, "nothing was taken off");

			memory.Keep("tank");
			for (var i = 0; i < 24; i++)
				Assert.That(memory.Tick(false, 25), Is.Null);

			Assert.That(memory.Tick(true, 25), Is.Null, "a detector again: the wait starts over");
			for (var i = 0; i < 24; i++)
				Assert.That(memory.Tick(false, 25), Is.Null);

			Assert.That(memory.Tick(false, 25), Is.EqualTo("tank"));
			Assert.That(memory.Held, Is.False);
			Assert.That(memory.Tick(false, 25), Is.Null, "once");
		}

		[Test]
		public void AForgottenCopyDoesNotComeBack()
		{
			var memory = new GeneralsDisguiseMemory<string>();
			memory.Keep("tank");
			memory.Forget();
			Assert.That(memory.Held, Is.False);
			for (var i = 0; i < 60; i++)
				Assert.That(memory.Tick(false, 25), Is.Null);
		}

		[Test]
		public void TheFuseBurnsFiftyTicksWarnsTwiceAndCannotBeCalledOff()
		{
			var fuse = new GeneralsFuseCount();
			Assert.That(fuse.Tick(false, 25), Is.False, "not lit");
			Assert.That(fuse.Light(50), Is.True);
			var warnings = new List<int>();
			for (var tick = 0; tick < 50; tick++)
			{
				Assert.That(fuse.Done, Is.False);
				if (fuse.Tick(false, 25))
					warnings.Add(tick);

				Assert.That(fuse.Light(50), Is.False, "lighting it again changes nothing");
			}

			Assert.That(warnings, Is.EqualTo(new[] { 0, 25 }));
			Assert.That(fuse.Done, Is.True);
			Assert.That(fuse.Tick(false, 25), Is.False);
		}

		[Test]
		public void APausedFuseKeepsWhatIsLeftAndStaysQuiet()
		{
			var fuse = new GeneralsFuseCount();
			fuse.Light(50);
			for (var tick = 0; tick < 10; tick++)
				fuse.Tick(false, 25);

			for (var tick = 0; tick < 100; tick++)
				Assert.That(fuse.Tick(true, 25), Is.False);

			Assert.That(fuse.Left, Is.EqualTo(40));
			var warnings = 0;
			for (var tick = 0; tick < 40; tick++)
				warnings += fuse.Tick(false, 25) ? 1 : 0;

			Assert.That(warnings, Is.EqualTo(1), "the second warning comes where the count left off");
			Assert.That(fuse.Done, Is.True);
		}

		[Test]
		public void TheBotHoldsTheBlastOnlyForItsOwnSideOnTheGround()
		{
			var info = new GeneralsOwnInBlastInfo();
			var ground = new BitSet<TargetableType>("Ground", "Vehicle");
			Assert.That(info.Counts(PlayerRelationship.Ally, ground, 2218), Is.True, "own and allied, at the edge");
			Assert.That(info.Counts(PlayerRelationship.Ally, ground, 2219), Is.False, "past the edge the blast does nothing");
			Assert.That(info.Counts(PlayerRelationship.Enemy, ground, 0), Is.False);
			Assert.That(info.Counts(PlayerRelationship.Neutral, ground, 0), Is.False);
			Assert.That(info.Counts(PlayerRelationship.Ally, new BitSet<TargetableType>("Air"), 0), Is.False, "an aircraft in the air");
			Assert.That(info.Counts(PlayerRelationship.Ally, new BitSet<TargetableType>("Ground", "Husk"), 0), Is.False, "a wreck");
		}

		[Test]
		public void AWaitingBotTruckGivesUpAfterTheLimitAndAShortBreakInTheAimDoesNotRestartIt()
		{
			var wait = new GeneralsWaitCount();
			for (var tick = 1; tick < 250; tick++)
				Assert.That(wait.Tick(true, 250), Is.False);

			Assert.That(wait.Tick(true, 250), Is.True);
			Assert.That(wait.Ticks, Is.EqualTo(0), "the next wait counts from the start");

			wait.Tick(true, 250);
			wait.Tick(false, 250);
			Assert.That(wait.Ticks, Is.EqualTo(0), "leaving or a clear blast starts it over");
			Assert.That(wait.Tick(true, 0), Is.False, "0 waits forever");

			Assert.That(GeneralsWaitCount.StillWaiting(true, 0, 2048, 25, 25), Is.True, "a repeated order breaks the aim for a moment");
			Assert.That(GeneralsWaitCount.StillWaiting(true, 0, 2048, 26, 25), Is.False);
			Assert.That(GeneralsWaitCount.StillWaiting(true, 2049L * 2049, 2048, 0, 25), Is.False, "driven off");
			Assert.That(GeneralsWaitCount.StillWaiting(false, 0, 2048, 0, 25), Is.False, "the blast is clear");
		}

		[Test]
		public void AnOrderBackToTheSpotGivenUpIsAnsweredWithTheNewChoiceWhileOwnUnitsStandThere()
		{
			Assert.That(GeneralsWaitCount.CallsBack(1, 4096L * 4096, 4096, true), Is.True);
			Assert.That(GeneralsWaitCount.CallsBack(0, 0, 4096, true), Is.False, "after the memory has run out the order counts");
			Assert.That(GeneralsWaitCount.CallsBack(100, 4097L * 4097, 4096, true), Is.False, "a target elsewhere");
			Assert.That(GeneralsWaitCount.CallsBack(100, 0, 4096, false), Is.False, "its own side has gone");
		}

		[Test]
		public void AMissingSequenceFallsBackAndNeverThrows()
		{
			Assert.That(GeneralsDisguiseRules.BodySequence(Has("idle", "damaged-idle"), true), Is.EqualTo("damaged-idle"));
			Assert.That(GeneralsDisguiseRules.BodySequence(Has("idle"), true), Is.EqualTo("idle"));
			Assert.That(GeneralsDisguiseRules.BodySequence(Has("stand"), false), Is.Null, "the truck is then drawn as itself");
			Assert.That(GeneralsDisguiseRules.TurretSequence(Has("idle"), false), Is.Null, "no turret on the copy");
			Assert.That(GeneralsDisguiseRules.TurretSequence(Has("turret"), true), Is.EqualTo("turret"));
			Assert.That(GeneralsDisguiseRules.TurretSequence(Has("turret", "damaged-turret"), true), Is.EqualTo("damaged-turret"));
		}
	}
}
