#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using System;
using System.IO;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// SPRITE-POOL-KEY-01 (design 02, test 8): a sprite cache key that names another file is that file's source identity
	// (SpriteCache.SourceIdOf), never the bare file name. Two maps can ship different files under one name, and the
	// cross-map sprite pool would then serve one map's masked sprite to the other.
	[TestFixture]
	public sealed class SpritePoolKeyPinTest
	{
		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		[Test]
		public void TheMaskCacheKeyIsASourceIdentityAtBothReservationSites()
		{
			var css = Source("mods/Cameo/Graphics/CameoSpriteSequence.cs");
			const string Key = "useHd ? cache.SourceIdOf(remasteredMaskFilename) : remapCacheKey);";

			var first = css.IndexOf(Key, StringComparison.Ordinal);
			Assert.That(first, Is.GreaterThan(0), "the Combine reservation site");
			Assert.That(css.IndexOf(Key, first + Key.Length, StringComparison.Ordinal), Is.GreaterThan(first), "the plain reservation site");
			Assert.That(css, Does.Not.Contain("(object)remasteredMaskFilename"), "no bare file name as a cache key");
		}
	}
}
