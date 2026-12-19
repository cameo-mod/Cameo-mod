#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors. This file is made
 * available under the terms of the GNU General Public License, version 3.
 */
#endregion

using System;
using System.IO;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.CA;
using OpenRA.Mods.CA.Widgets.Logic;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class Pt1219Mem01LifetimeTest
	{
		sealed class WorldKey { }
		sealed record QueueWithWorld(WorldKey Owner);

		[MethodImpl(MethodImplOptions.NoInlining)]
		static WeakReference Populate(AIUtils.QueueSnapshotCache<WorldKey, QueueWithWorld> cache)
		{
			var world = new WorldKey();
			var first = cache.Get(world, 17);
			Assert.That(first[0].Owner, Is.SameAs(world));
			Assert.That(cache.Get(world, 17), Is.SameAs(first));
			Assert.That(cache.Get(world, 18), Is.Not.SameAs(first));
			return new WeakReference(world);
		}

		[Test]
		public void QueueSnapshotBacklinkDoesNotKeepItsKeyAlive()
		{
			var cache = new AIUtils.QueueSnapshotCache<WorldKey, QueueWithWorld>(static world => [new(world)]);
			var active = new WorldKey();
			var activeSnapshot = cache.Get(active, 17);
			Assert.That(activeSnapshot[0].Owner, Is.SameAs(active));
			var retired = Populate(cache);

			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();

			Assert.That(retired.IsAlive, Is.False);
			Assert.That(cache.Get(active, 17), Is.SameAs(activeSnapshot));
			GC.KeepAlive(active);
			GC.KeepAlive(cache);
		}

		[TestCase(true)]
		[TestCase(false)]
		public void ProductionTabsCleanupDetachesEachEventOnceInEitherOrder(bool transitionFirst)
		{
			Action beforeGameStart = null;
			Action paletteChanged = null;
			var callbacks = 0;
			var cleanups = 0;
			Action onPaletteChanged = () => callbacks++;
			ProductionTabsLogicCA.SubscriptionCleanup cleanup = null;
			cleanup = new ProductionTabsLogicCA.SubscriptionCleanup(() =>
			{
				cleanups++;
				beforeGameStart -= cleanup.Dispose;
				paletteChanged -= onPaletteChanged;
			});
			beforeGameStart += cleanup.Dispose;
			paletteChanged += onPaletteChanged;
			paletteChanged.Invoke();

			if (transitionFirst)
				beforeGameStart.Invoke();

			cleanup.Dispose();
			beforeGameStart?.Invoke();
			cleanup.Dispose();
			paletteChanged?.Invoke();

			Assert.That(callbacks, Is.EqualTo(1));
			Assert.That(cleanups, Is.EqualTo(1));
			Assert.That(beforeGameStart, Is.Null);
			Assert.That(paletteChanged, Is.Null);
		}

		[Test]
		public void TabsUseTheSameCleanupForWidgetDisposalAndGameTransition()
		{
			var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source",
				"mods/CA/Widgets/Logic/Ingame/ProductionTabsLogicCA.cs")).Replace("\r\n", "\n");

			Assert.That(source, Does.Contain("Game.BeforeGameStart += subscriptions.Dispose;"));
			Assert.That(source, Does.Contain("if (disposing)\n\t\t\t\tsubscriptions.Dispose();"));
			Assert.That(source, Does.Contain("palette.OnIconCountChanged -= updateBackground;"));
			Assert.That(source, Does.Contain("world.ActorAdded -= tabs.ActorChanged;"));
			Assert.That(source, Does.Contain("world.ActorRemoved -= tabs.ActorChanged;"));
		}
	}
}
