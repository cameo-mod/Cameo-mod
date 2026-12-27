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
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Code that runs every tick makes no throwaway objects, and does what the code it replaced did.</summary>
	[TestFixture]
	public sealed class TickAllocationTest
	{
		sealed class Requester : IBotRequestPauseUnitProduction
		{
			public bool PauseUnitProduction { get; set; }
		}

		[TestCase(typeof(FireArmamentAtPositionInstance), "Tick")]
		[TestCase(typeof(GeneralsRiderChange), "OpenRA.Traits.ITick.Tick")]
		[TestCase(typeof(GeneralsUnitBuilderBotModule), "OpenRA.Mods.Common.Traits.IBotTick.BotTick")]
		public void TheTickMakesNoDelegateClosureOrList(Type type, string method)
		{
			var tick = type.GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
			Assert.That(tick, Is.Not.Null, method);
			Assert.That(ThrowawayObjects(tick), Is.Empty);
		}

		[Test]
		public void NobodyRidingCostsNothing()
		{
			var riders = (ITick)new GeneralsHijackRiders();
			Assert.That(Allocated(() => riders.Tick(null)), Is.Zero);
		}

		[Test]
		public void TheShortestWaitIsTheSmallestOne()
		{
			var random = new Random(1225);
			for (var run = 0; run < 2000; run++)
			{
				var waits = Enumerable.Range(0, random.Next(6)).Select(_ => random.Next(2000)).ToArray();
				var shortest = -1;
				foreach (var wait in waits)
					shortest = FireArmamentAtPositionInstance.Shorter(shortest, wait);

				Assert.That(shortest, Is.EqualTo(waits.Length > 0 ? waits.Min() : -1));
			}
		}

		[Test]
		public void TheIntervalsCountDownAsBefore()
		{
			var random = new Random(1225);
			var keys = new List<string>();
			var now = new Dictionary<string, int>();
			var before = new Dictionary<string, int>();
			for (var tick = 0; tick < 5000; tick++)
			{
				if (random.Next(10) == 0)
				{
					var name = "unit" + random.Next(8);
					var interval = random.Next(40);
					now[name] = interval;
					before[name] = interval;
				}

				GeneralsUnitBuilderBotModule.CountDown(now, keys);
				foreach (var i in before.ToList())
				{
					before[i.Key]--;
					if (before[i.Key] <= 0)
						before.Remove(i.Key);
				}

				Assert.That(now, Is.EqualTo(before));
			}

			var none = new Dictionary<string, int>();
			Assert.That(Allocated(() => GeneralsUnitBuilderBotModule.CountDown(none, keys)), Is.Zero);
		}

		[Test]
		public void APauseByAnotherModuleIsSeenAsBefore()
		{
			for (var mask = 0; mask < 8; mask++)
			{
				var requests = Enumerable.Range(0, 3).Select(i => new Requester { PauseUnitProduction = (mask & (1 << i)) != 0 }).ToArray<IBotRequestPauseUnitProduction>();
				foreach (var own in new[] { requests[0], requests[1], requests[2], null })
					Assert.That(GeneralsUnitBuilderBotModule.PausedByAnother(requests, own),
						Is.EqualTo(requests.Any(r => !ReferenceEquals(r, own) && r.PauseUnitProduction)));
			}
		}

		static long Allocated(Action action)
		{
			for (var i = 0; i < 100; i++)
				action();

			var before = GC.GetAllocatedBytesForCurrentThread();
			for (var i = 0; i < 100; i++)
				action();

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}

		/// <summary>Delegates, closure objects and ToList calls in the compiled method.</summary>
		static List<string> ThrowawayObjects(MethodInfo method)
		{
			var codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
				.Select(f => (OpCode)f.GetValue(null)).ToDictionary(c => (ushort)c.Value);
			var il = method.GetMethodBody().GetILAsByteArray();
			var found = new List<string>();
			for (var at = 0; at < il.Length;)
			{
				ushort value = il[at++];
				if (value == 0xFE)
					value = (ushort)(0xFE00 | il[at++]);

				var code = codes[value];
				if (code.OperandType == OperandType.InlineMethod)
				{
					var called = method.Module.ResolveMethod(BitConverter.ToInt32(il, at), method.DeclaringType.GetGenericArguments(), null);
					var type = called.DeclaringType;
					if (code == OpCodes.Newobj && (typeof(Delegate).IsAssignableFrom(type) || type.IsDefined(typeof(CompilerGeneratedAttribute))))
						found.Add("new " + type.Name);
					else if (type == typeof(Enumerable) && called.Name == nameof(Enumerable.ToList))
						found.Add("ToList");
				}

				at += code.OperandType switch
				{
					OperandType.InlineNone => 0,
					OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
					OperandType.InlineVar => 2,
					OperandType.InlineI8 or OperandType.InlineR => 8,
					OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
					_ => 4
				};
			}

			return found;
		}
	}
}
