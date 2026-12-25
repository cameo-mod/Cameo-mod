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
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// JIT-WARM-03: the load warm-up spends its places on the bot code and on what it calls, not on unused methods of List<T> and the like.
	// This assembly counts as mod code for the walk, because its name starts with OpenRA.Mods.Cameo.
	[TestFixture]
	public sealed class JitWarm03Test
	{
		const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

		struct Probe
		{
			public int Value;
		}

		sealed class ProbeThing
		{
			public override string ToString() => "probe";
		}

		static class ProbeCode
		{
			public static int Start(int value)
			{
				var list = new List<Probe> { new() { Value = value } };
				return Middle(list) + new ProbeThing().ToString().Length;
			}

			static int Middle(List<Probe> list) => Last(list.Count);

			static int Last(int count) => count + 1;
		}

		static object NewWalk()
		{
			var type = typeof(ExpansionPlannerBotModule).GetNestedType("BotCodeWalk", Any);
			Assert.That(type, Is.Not.Null);
			var walk = Activator.CreateInstance(type, true);
			Func<IEnumerable<MethodBase>> start = () => new MethodBase[] { typeof(ProbeCode).GetMethod(nameof(ProbeCode.Start), Any) };
			type.GetMethod("Name", Any).Invoke(walk, new object[] { "probe", start });
			return walk;
		}

		static void Run(object walk, string method) => walk.GetType().GetMethod(method, Any).Invoke(walk, null);

		static object Walk()
		{
			var walk = NewWalk();
			Run(walk, "Drain");
			return walk;
		}

		static object Field(object walk, string name) => walk.GetType().GetField(name, Any).GetValue(walk);

		static int Count(object walk, string name) => ((ICollection)Field(walk, name)).Count;

		static HashSet<(IntPtr, RuntimeTypeHandle)> Prepared(object walk) => (HashSet<(IntPtr, RuntimeTypeHandle)>)Field(walk, "prepared");

		static bool Has(HashSet<(IntPtr, RuntimeTypeHandle)> prepared, MethodBase method) =>
			prepared.Contains((method.MethodHandle.Value, method.DeclaringType.TypeHandle));

		[Test]
		public void TheWalkTakesWhatIsCalledAndTheVirtualMethodsOfAnOutsideType()
		{
			var prepared = Prepared(Walk());
			Assert.That(Has(prepared, typeof(ProbeCode).GetMethod("Last", Any)), Is.True, "own code, two calls deep");
			Assert.That(Has(prepared, typeof(List<Probe>).GetMethod("Add")), Is.True, "called");
			Assert.That(Has(prepared, typeof(List<Probe>).GetMethod("RemoveAt")), Is.True, "virtual: a call through an interface is not visible");

			var unused = typeof(List<Probe>).GetMethods(Any).Where(m => m.Name == "BinarySearch").ToArray();
			Assert.That(unused, Is.Not.Empty);
			Assert.That(unused.Any(m => Has(prepared, m)), Is.False, "neither called nor virtual");
		}

		[Test]
		public void OwnMethodsWaitInTheirOwnLineAndHaveRoomAboveTheClamp()
		{
			var walk = Walk();
			Assert.That(Count(walk, "ownPending"), Is.Zero, "drained");
			Assert.That(Count(walk, "pending"), Is.Zero, "drained");

			var limit = walk.GetType().GetMethod("Limit", Any);
			var own = (int)limit.Invoke(walk, new object[] { typeof(ProbeCode) });
			var other = (int)limit.Invoke(walk, new object[] { typeof(List<Probe>) });
			Assert.That(own, Is.GreaterThan(other));
		}

		[Test]
		public void OwnMethodsAndSlotsAreDoneBeforeAnyOutsideMethod()
		{
			var walk = NewWalk();
			var ownOnly = walk.GetType().GetField("ownOnly", Any);
			ownOnly.SetValue(walk, true);
			Run(walk, "Drain");
			Run(walk, "PrepareSlots");

			Assert.That(Has(Prepared(walk), typeof(ProbeCode).GetMethod("Last", Any)), Is.True, "own code");
			Assert.That(Has(Prepared(walk), typeof(List<Probe>).GetMethod("Add")), Is.False, "outside code waits");
			Assert.That(Count(walk, "pending"), Is.GreaterThan(0), "outside code waits");
			Assert.That(Count(walk, "ownSlots"), Is.GreaterThan(0), "ToString of the probe");
			Assert.That(Field(walk, "ownSlotsFilled"), Is.EqualTo(Count(walk, "ownSlots")), "own slots filled first");
			Assert.That(Field(walk, "otherSlotsFilled"), Is.Zero);

			ownOnly.SetValue(walk, false);
			Run(walk, "Drain");
			Run(walk, "PrepareSlots");

			Assert.That(Has(Prepared(walk), typeof(List<Probe>).GetMethod("Add")), Is.True);
			Assert.That(Count(walk, "otherSlots"), Is.GreaterThan(0));
			Assert.That(Field(walk, "ownSlotsFilled"), Is.EqualTo(Count(walk, "ownSlots")));
			Assert.That(Field(walk, "otherSlotsFilled"), Is.EqualTo(Count(walk, "otherSlots")));
		}

		[Test]
		public void TheLoadUsesThatOrderAndKeepsTimeForTheSlots()
		{
			var type = typeof(ExpansionPlannerBotModule).GetNestedType("BotCodeWalk", Any);
			double Seconds(string name) => (double)type.GetField(name, Any).GetRawConstantValue();
			Assert.That(Seconds("OutsideSeconds"), Is.LessThan(Seconds("SlotSeconds")));

			var file = Path.Combine(AppContext.BaseDirectory, "source", "mods/Cameo/Traits/BotModules/ExpansionPlannerBotModule.Prewarm.cs");
			var source = File.ReadAllText(file);
			var at = source.IndexOf("void PrepareNamed(", StringComparison.Ordinal);
			Assert.That(at, Is.GreaterThan(0));
			foreach (var step in new[] { "ownOnly = true;", "Drain();", "PrepareSlots();", "ownOnly = false;", "Drain();", "PrepareSlots();" })
			{
				var next = source.IndexOf(step, at, StringComparison.Ordinal);
				Assert.That(next, Is.GreaterThan(at), step);
				at = next + step.Length;
			}

			Assert.That(at, Is.LessThan(source.IndexOf("void PrepareRest(", StringComparison.Ordinal)), "all steps are in PrepareNamed");
		}

		[Test]
		public void TheGeneralsPackCountsAsBotCodeByNameOnly()
		{
			// Made here, because the pack itself is not referenced and can be missing.
			var pack = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("OpenRA.Mods.Generals.Probe"), AssemblyBuilderAccess.Run)
				.DefineDynamicModule("probe").DefineType("Probe").CreateType();
			var isModType = typeof(ExpansionPlannerBotModule).GetNestedType("BotCodeWalk", Any).GetMethod("IsModType", Any);
			Assert.That(isModType.Invoke(null, new object[] { pack }), Is.True);
			Assert.That(isModType.Invoke(null, new object[] { typeof(ProbeCode) }), Is.True);
			Assert.That(isModType.Invoke(null, new object[] { typeof(OpenRA.Mods.Common.Traits.BuildingInfo) }), Is.False);
		}
	}
}
