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

using NUnit.Framework;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Test
{
	[TestFixture]
	public sealed class WithFacingDeathAnimationTest
	{
		sealed class FacingStub : IFacing
		{
			public WAngle TurnSpeed => WAngle.Zero;
			public WAngle Facing { get; set; }
			public WRot Orientation => WRot.None;
		}

		[TestCase(0)]
		[TestCase(256)]
		[TestCase(512)]
		[TestCase(768)]
		public void DeathUsesCurrentBodyFacing(int yaw)
		{
			var actorFacing = new FacingStub { Facing = new WAngle(37) };
			actorFacing.Facing = new WAngle(yaw);
			Assert.That(WithFacingDeathAnimation.DeathFacing(actorFacing), Is.EqualTo(new WAngle(yaw)));
		}

		[Test]
		public void NoFacingKeepsTheEngineDefault()
		{
			Assert.That(WithFacingDeathAnimation.DeathFacing(null), Is.EqualTo(WAngle.Zero));
		}

		[Test]
		public void UsesTheExistingEngineInfoFieldsAndDefaults()
		{
			var original = new WithDeathAnimationInfo();
			var facing = new WithFacingDeathAnimationInfo();
			Assert.Multiple(() =>
			{
				Assert.That(facing.DeathSequence, Is.EqualTo(original.DeathSequence));
				Assert.That(facing.DeathTypes, Is.SameAs(original.DeathTypes));
				Assert.That(facing.UseDeathTypeSuffix, Is.EqualTo(original.UseDeathTypeSuffix));
				Assert.That(facing.DeathSequencePalette, Is.EqualTo(original.DeathSequencePalette));
				Assert.That(facing.DeathPaletteIsPlayerPalette, Is.EqualTo(original.DeathPaletteIsPlayerPalette));
				Assert.That(facing.FallbackSequence, Is.EqualTo(original.FallbackSequence));
				Assert.That(facing.CrushedSequence, Is.EqualTo(original.CrushedSequence));
				Assert.That(facing.CrushedSequencePalette, Is.EqualTo(original.CrushedSequencePalette));
				Assert.That(facing.CrushedPaletteIsPlayerPalette, Is.EqualTo(original.CrushedPaletteIsPlayerPalette));
				Assert.That(facing.Delay, Is.EqualTo(original.Delay));
			});
		}
	}
}


