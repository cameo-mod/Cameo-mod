#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion


using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	[TestFixture]
	public sealed class SpyPolicy01Test
	{
		[TestCase("SpyInfiltrate", 800, 800)]
		[TestCase("TechStealerInfiltrate", 1200, 1200)]
		[TestCase("Structure", 2000, 0)]
		[TestCase("SpyInfiltrate", -1, 0)]
		public void OnlyMatchedKnownEffectsCanBid(string effect, int cost, int expected)
		{
			Assert.That(EngineerBotModule.SpyScore(new BitSet<TargetableType>(effect), cost), Is.EqualTo(expected));
			Assert.That(EngineerBotModule.SpyScore(default, cost), Is.Zero);
		}

		[Test]
		public void BothAdaptersBelongToTheExistingMissionOwner()
		{
			Assert.That(typeof(IInfiltrationPayoff).IsAssignableFrom(typeof(EngineerBotModule)), Is.True);
			Assert.That(typeof(IInfiltratorRoute).IsAssignableFrom(typeof(EngineerBotModule)), Is.True);
			Assert.That(new EngineerBotModuleInfo().SpyPolicy, Is.False);
		}

		[TestCase(11, 3, 5, true)]
		[TestCase(12, 3, 5, false)]
		[TestCase(11, 4, 5, false)]
		[TestCase(11, 3, 6, false)]
		public void DeferredExitHasOnlyOneVisitAtTheSameEndpoints(int tick, int moverX, int targetX, bool valid)
		{
			Assert.That(EngineerBotModule.SpyProbeCurrent(10, tick, new CPos(3, 2), new CPos(5, 2),
				new CPos(moverX, 2), new CPos(targetX, 2)), Is.EqualTo(valid));
		}

		[Test]
		public void BothDirectionsExemptOnlyTheObjectiveFringeFromExposure()
		{
			var objective = new CPos(8, 2);
			var home = new CPos(1, 2);
			var fringe = new CPos(6, 2);
			var door = new CPos(7, 2);
			int Exposure(CPos c) => c == fringe ? 1 : 0;
			var inward = new[] { home, fringe, door };
			var outward = new[] { door, fringe, home };
			Assert.That(EngineerBotModule.SneakRouteAccepts(inward, 0, objective, 2, 0, Exposure, _ => false), Is.True);
			Assert.That(EngineerBotModule.SneakRouteAccepts(outward, 0, objective, 2, 0, Exposure, _ => false), Is.True);
			Assert.That(EngineerBotModule.SneakRouteAccepts(outward, 0, home, 2, 0, Exposure, _ => false), Is.False);
			Assert.That(EngineerBotModule.SneakRouteAccepts(outward, 0, objective, 2, 0, Exposure, c => c == fringe), Is.False);
		}

		[Test]
		public void TheSecondLegCannotPassWithALethalEnd()
		{
			var from = new CPos(5, 6);
			var end = new CPos(5, 7);
			Assert.That(EngineerBotModule.SneakRouteAccepts(new[] { from, end }, 0, end, 1, 0, _ => 0, c => c == end), Is.False);
			Assert.That(EngineerBotModule.SneakRouteAccepts(new[] { from, end }, 0, end, 1, 0, _ => 0, _ => false), Is.True);
		}
	}
}
