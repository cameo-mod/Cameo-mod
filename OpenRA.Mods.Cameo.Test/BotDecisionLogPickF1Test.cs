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
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// BDL-COMPLETE-01 Fable F1 (R_BDL_SINK_02 bbca21f9): the production "pick" records must be written in a normal build. Checked on the COMPILED
	// assembly, not the source text: the pick sites call plain wrappers, the wrappers carry no [Conditional] and their IL calls NotePick.
	[TestFixture]
	public sealed class BotDecisionLogPickF1Test
	{
		const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

		static readonly string[] Wrappers = { "PickNone", "PickRefuse", "PickAccept", "PickEmpty" };

		static IEnumerable<string> CalledMethodNames(MethodBase method)
		{
			var il = method.GetMethodBody()?.GetILAsByteArray();
			if (il == null)
				yield break;

			// call (0x28) and callvirt (0x6F) take a 4-byte method token; a stray match that is not a method token fails to resolve and is skipped.
			for (var i = 0; i + 4 < il.Length; i++)
			{
				if (il[i] != 0x28 && il[i] != 0x6F)
					continue;

				var token = BitConverter.ToInt32(il, i + 1);
				MethodBase target = null;
				try
				{
					target = method.Module.ResolveMethod(token, method.DeclaringType.GetGenericArguments(), null);
				}
				catch (ArgumentException)
				{
				}
				catch (BadImageFormatException)
				{
				}

				if (target != null)
					yield return target.Name;
			}
		}

		[Test]
		public void TheWrappersAreNotConditionalAndWriteThePickRecord()
		{
			var type = typeof(UnitBuilderBotModuleCA);
			foreach (var name in Wrappers)
			{
				var method = type.GetMethod(name, All);
				Assert.That(method, Is.Not.Null, name);
				Assert.That(method.GetCustomAttributes<ConditionalAttribute>(), Is.Empty, name + " must run in every build");
				Assert.That(CalledMethodNames(method), Does.Contain("NotePick"), name + " writes the decision record");
			}

			Assert.That(type.GetMethod("NotePick", All).GetCustomAttributes<ConditionalAttribute>(), Is.Empty);
		}

		[Test]
		public void ThePickSitesCallTheWrappers()
		{
			var called = new HashSet<string>();
			foreach (var method in typeof(UnitBuilderBotModuleCA).GetMethods(All).Cast<MethodBase>().Concat(typeof(UnitBuilderBotModuleCA).GetConstructors(All)))
				if (!Wrappers.Contains(method.Name))
					foreach (var n in CalledMethodNames(method))
						called.Add(n);

			// Local functions and lambdas compile to methods of the same type (or nested display classes); include those.
			foreach (var nested in typeof(UnitBuilderBotModuleCA).GetNestedTypes(BindingFlags.NonPublic))
				foreach (var method in nested.GetMethods(All))
					foreach (var n in CalledMethodNames(method))
						called.Add(n);

			foreach (var name in Wrappers)
				Assert.That(called, Does.Contain(name), name + " is called from a pick site");
		}
	}
}
