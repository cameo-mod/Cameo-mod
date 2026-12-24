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
using System.Linq;
using System.Reflection;
using System.Runtime;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// JIT-WARM-02: the load warm-up really compiles virtual and interface methods, and the marked generic method can be named for it.
	[TestFixture]
	public sealed class JitWarm02Test
	{
		interface IProbe
		{
			int Run(int value);
		}

		abstract class StateBase
		{
			public abstract int Run(int value);
		}

		sealed class WarmInterfaceProbe : IProbe
		{
			[MethodImpl(MethodImplOptions.NoInlining)]
			public int Run(int value) => value * 31 + 7;
		}

		sealed class HelperProbe : IProbe
		{
			[MethodImpl(MethodImplOptions.NoInlining)]
			public int Run(int value) => value + 1;
		}

		sealed class WarmStateProbe : StateBase
		{
			[MethodImpl(MethodImplOptions.NoInlining)]
			public override int Run(int value) => value * 17 + 5;
		}

		sealed class PlainStateProbe : StateBase
		{
			[MethodImpl(MethodImplOptions.NoInlining)]
			public override int Run(int value) => value * 13 + 3;
		}

		static long Compiled() => JitInfo.GetCompiledMethodCount(currentThread: true);

		[Test]
		public void AnInterfaceMethodIsCompiledBeforeItsFirstCall()
		{
			// The helper itself must be compiled before the count starts.
			ExpansionPlannerBotModule.CompileSlot(typeof(HelperProbe).GetMethod(nameof(HelperProbe.Run)), Array.Empty<RuntimeTypeHandle>());
			IProbe probe = new WarmInterfaceProbe();
			Compiled();
			var start = Compiled();
			ExpansionPlannerBotModule.CompileSlot(typeof(WarmInterfaceProbe).GetMethod(nameof(WarmInterfaceProbe.Run)), Array.Empty<RuntimeTypeHandle>());
			Assert.That(Compiled() - start, Is.GreaterThan(0), "compiled by the pass");
			var before = Compiled();
			var result = probe.Run(3);
			var after = Compiled();
			Assert.That(after - before, Is.Zero, "nothing left for the first call");
			Assert.That(result, Is.EqualTo(100));
		}

		[Test]
		public void AnOverriddenStateMethodIsCompiledBeforeItsFirstCall()
		{
			StateBase plain = new PlainStateProbe();
			RuntimeHelpers.PrepareMethod(typeof(PlainStateProbe).GetMethod(nameof(PlainStateProbe.Run)).MethodHandle);
			Compiled();
			var plainBefore = Compiled();
			plain.Run(3);
			var plainLeft = Compiled() - plainBefore;
			TestContext.Out.WriteLine("PrepareMethod alone left " + plainLeft + " compile(s) for the first call");

			StateBase state = new WarmStateProbe();
			ExpansionPlannerBotModule.CompileSlot(typeof(WarmStateProbe).GetMethod(nameof(WarmStateProbe.Run)), Array.Empty<RuntimeTypeHandle>());
			var before = Compiled();
			var result = state.Run(3);
			var after = Compiled();
			Assert.That(after - before, Is.Zero, "nothing left for the first call");
			Assert.That(result, Is.EqualTo(56));
		}

		[Test]
		public void EveryMarkedFloodMethodCanBeClosedOverTheLiveTerrainView()
		{
			var marked = typeof(TacticalFlood).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
				.Where(m => (m.MethodImplementationFlags & MethodImplAttributes.AggressiveOptimization) != 0).ToArray();
			Assert.That(marked.Select(m => m.Name), Is.EqualTo(new[] { "AccessBeyond" }));
			var closed = marked[0].MakeGenericMethod(typeof(TacticalTerrainView));
			Assert.That(closed.MethodImplementationFlags & MethodImplAttributes.AggressiveOptimization, Is.Not.EqualTo((MethodImplAttributes)0), "the mark is seen on the closed method too");
		}
	}
}
