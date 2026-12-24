#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

#if CAMEO_DEV_LOGGING
using System.Text;
#endif
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class HeapSmall01Test
	{
		[Test]
		public void SharedAppearanceKeepsEachSightingsOwnStamp()
		{
			var template = new ObservedActor.Appearance(new FogStyleActor { Value = 32, Cloaked = true });
			var first = new ObservedActor { ActorID = 7, LastSeenTick = 8, Location = new CPos(1, 2), StyleTemplate = template };
			var second = new ObservedActor { ActorID = 9, LastSeenTick = 10, Location = new CPos(3, 4), StyleTemplate = template };
			var shown = second.StyleAppearance.Value;
			Assert.That(shown.Cell, Is.EqualTo(second.Location));
			Assert.That(shown.LastSeenTick, Is.EqualTo(10));
			Assert.That(shown.Cloaked, Is.True);
			shown.Value = 0;
			Assert.That(first.StyleAppearance.Value.ActorId, Is.EqualTo(7u));
			Assert.That(first.StyleAppearance.Value.Cell, Is.EqualTo(first.Location));
			Assert.That(first.StyleAppearance.Value.Value, Is.EqualTo(32));
			Assert.That(new ObservedActor().StyleAppearance, Is.Null);
		}

		[Test]
		public void AllocatorIsStableAndPrivatePerSquad()
		{
			var squad = new TargetPrioSquadState();
			Assert.That(squad.Alloc, Is.SameAs(squad.Alloc));
			Assert.That(squad.Alloc, Is.Not.SameAs(new TargetPrioSquadState().Alloc));
		}

#if CAMEO_DEV_LOGGING
		[Test]
		public void RecommitPreservesTextAndSequence()
		{
			var line = BotDecisionLine.Begin("test", 11).Str("key", "a\n\"b");
			var batch = new StringBuilder();
			line.AppendTo(batch, 1);
			batch.Append('\n');
			line.AppendTo(batch, long.MaxValue);
			Assert.That(batch.ToString(), Is.EqualTo(line.Build(1) + "\n" + line.Build(long.MaxValue)));
		}
#endif
	}
}
