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

using System;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>A jet looking for a field asks every field of its owner for a place. Empty places are null in that array, and the engine's
	/// Actor.Equals throws when handed null, so the question must not be asked with Equals.</summary>
	[TestFixture]
	public sealed class RunwayPlaceTest
	{
		sealed class Jet : IEquatable<Jet>
		{
			public int Id;

			// as the engine's Actor.Equals: no null check
			public bool Equals(Jet other) => Id == other.Id;
			public override bool Equals(object obj) => Equals(obj as Jet);
			public override int GetHashCode() => Id;
		}

		static readonly Func<Jet, bool> Empty = j => j == null;

		[Test]
		public void AnEmptyPlaceTakesAJetThatHasNone()
		{
			var jet = new Jet { Id = 1 };
			Assert.That(GeneralsRunway.HasPlace(new Jet[] { new() { Id = 2 }, null }, jet, Empty), Is.True);
			Assert.That(GeneralsRunway.HasPlace(new Jet[4], jet, Empty), Is.True);
		}

		[Test]
		public void AJetFindsItsPlaceBehindAnEmptiedOne()
		{
			var jet = new Jet { Id = 1 };
			Assert.That(GeneralsRunway.HasPlace(new[] { null, jet, new Jet { Id = 2 } }, jet, Empty), Is.True);
		}

		[Test]
		public void TheJetsOwnPlaceIsFoundBehindAnEmptyOne()
		{
			var jet = new Jet { Id = 1 };
			Assert.That(GeneralsRunway.PlaceOf(new[] { null, null, jet }, jet), Is.EqualTo(2));
			Assert.That(GeneralsRunway.PlaceOf(new Jet[4], jet), Is.EqualTo(-1));
		}

		[Test]
		public void AFullFieldHasNoPlaceForAnotherJet()
		{
			var jet = new Jet { Id = 1 };
			Assert.That(GeneralsRunway.HasPlace(new[] { new Jet { Id = 2 }, new Jet { Id = 3 } }, jet, Empty), Is.False);
		}
	}
}
