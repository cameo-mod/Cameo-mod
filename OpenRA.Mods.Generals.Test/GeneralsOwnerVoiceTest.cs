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
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Unit lines retail plays for the owner only: a machine whose player does not own the unit hears nothing.</summary>
	[TestFixture]
	public sealed class GeneralsOwnerVoiceTest
	{
		const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

		[Test]
		public void OnlyTheOwnersMachineHears()
		{
			var owner = new object();
			Assert.That(GeneralsOwnerVoice.Hears(owner, owner), Is.True);
			Assert.That(GeneralsOwnerVoice.Hears(owner, new object()), Is.False);
			Assert.That(GeneralsOwnerVoice.Hears(owner, null), Is.False, "a spectator or a replay viewer has no player");
		}

		[TestCase(typeof(GeneralsSuppliesDepletedVoice))]
		[TestCase(typeof(LotusCashHackPower))]
		public void TheLineAsksWhoOwnsTheUnit(Type type)
		{
			Assert.That(Calls(type, typeof(GeneralsOwnerVoice)), Is.True);
		}

		static bool Calls(Type type, Type callee)
		{
			foreach (var method in type.GetMethods(Declared).Cast<MethodBase>())
			{
				var il = method.GetMethodBody()?.GetILAsByteArray();
				if (il == null)
					continue;

				for (var i = 0; i + 4 < il.Length; i++)
				{
					// call, followed by a four byte token
					if (il[i] != 0x28)
						continue;

					try
					{
						if (type.Module.ResolveMember(BitConverter.ToInt32(il, i + 1)).DeclaringType == callee)
							return true;
					}
					catch (Exception e) when (e is ArgumentException or BadImageFormatException)
					{
						// the byte was part of another instruction's operand, not an opcode
					}
				}
			}

			return type.GetNestedTypes(Declared).Any(n => Calls(n, callee));
		}
	}
}
