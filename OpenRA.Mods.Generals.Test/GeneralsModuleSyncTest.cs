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
using NUnit.Framework;
using OpenRA.Mods.Generals.Traits;

namespace OpenRA.Mods.Generals.Test
{
	/// <summary>Sync between players: every machine in a game draws the same numbers from the synced random generator, in the same order.
	/// The tests read the module's compiled code, so a new draw cannot appear without being looked at.</summary>
	[TestFixture]
	public sealed class GeneralsModuleSyncTest
	{
		const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

		// each of these was read: nothing that depends on the local viewer decides whether, or how often, it draws
		static readonly string[] SyncedDraws =
		{
			"AutoDeployer", "CashHackPower", "ClassicAirstrikePower", "CombatDropActivity", "GeneralsCombatDrop", "GeneralsConditionSound",
			"GeneralsVehicleHack", "SalvageCrateAction", "WithFacingDeathAnimation"
		};

		// what differs from one player's machine to the next
		static readonly string[] LocalViewer = { "FogObscures", "ShroudObscures", "get_RenderPlayer", "get_LocalPlayer" };

		/// <summary>The members of World that the code of a type (with its lambdas and nested classes) calls or reads.</summary>
		static HashSet<string> WorldMembersUsed(Type type)
		{
			var used = new HashSet<string>();
			var methods = type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared));
			foreach (var method in methods)
			{
				var il = method.GetMethodBody()?.GetILAsByteArray();
				if (il == null)
					continue;

				var typeArguments = type.IsGenericType ? type.GetGenericArguments() : null;
				var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
				for (var i = 0; i + 4 < il.Length; i++)
				{
					// call, callvirt, ldfld, ldflda, each followed by a four byte token
					if (il[i] != 0x28 && il[i] != 0x6F && il[i] != 0x7B && il[i] != 0x7C)
						continue;

					try
					{
						var member = type.Module.ResolveMember(BitConverter.ToInt32(il, i + 1), typeArguments, methodArguments);
						if (member.DeclaringType == typeof(World))
							used.Add(member.Name);
					}
					catch (Exception e) when (e is ArgumentException or BadImageFormatException)
					{
						// the byte was part of another instruction's operand, not an opcode
					}
				}
			}

			foreach (var nested in type.GetNestedTypes(Declared))
				used.UnionWith(WorldMembersUsed(nested));

			return used;
		}

		[Test]
		public void TheCaptureSoundDrawsNothingSyncedForAnyViewer()
		{
			var used = WorldMembersUsed(typeof(GeneralsCaptureSound));

			// it is the fog test that makes a fogged and an unfogged viewer take different paths
			Assert.That(used, Does.Contain("FogObscures"));

			// so neither of them may draw: the count is the same on every machine because it is zero
			Assert.That(used, Does.Not.Contain("SharedRandom"));
		}

		[Test]
		public void OnlyReadTypesDrawFromTheSyncedGenerator()
		{
			var drawing = 0;
			foreach (var type in typeof(GeneralsCaptureSound).Assembly.GetTypes().Where(t => !t.IsNested))
			{
				var used = WorldMembersUsed(type);
				if (!used.Contains("SharedRandom"))
					continue;

				drawing++;
				Assert.That(SyncedDraws, Does.Contain(type.Name), type.Name + " draws from World.SharedRandom: check that no local condition "
					+ "(fog, render player, a setting) decides whether it draws, then add it to SyncedDraws");
				Assert.That(used.Intersect(LocalViewer), Is.Empty, type.Name + " draws from World.SharedRandom and also asks who is watching");
			}

			Assert.That(drawing, Is.GreaterThan(0), "the reader of the compiled code found no draw at all");
		}

		// the path as it was computed in floating point, which differs between operating systems
		static (double X, double Y) Before(int ticks, int duration, int distance, int amplitude, int vx, int vy)
		{
			double dirX = 1, dirY = 0;
			var length = Math.Sqrt(((double)vx * vx) + ((double)vy * vy));
			if (length > 0)
			{
				dirX = vx / length;
				dirY = vy / length;
			}

			var f = (double)ticks / duration;
			var along = (f * distance) - (distance * 0.5);
			var across = Math.Sin((f * 2 * Math.PI) - Math.PI) * amplitude;
			return (Math.Round((along * dirX) - (across * dirY)), Math.Round((along * dirY) + (across * dirX)));
		}

		[Test]
		public void TheBeamSweepStaysWithinAFewUnitsOfTheOldPath()
		{
			var hosts = new[] { (0, 0), (1024, 0), (0, -1024), (-5000, 3000), (123, -45678), (262144, 262144), (-700000, -1), (7, 5) };
			var sweeps = new[] { (6826, 1707), (13652, 1707), (6826, 0) };
			foreach (var (vx, vy) in hosts)
			{
				var (dirX, dirY) = ParticleBeamSweep.Direction(vx, vy);
				foreach (var duration in new[] { 1, 37, 240, 300, 450 })
				{
					foreach (var (distance, amplitude) in sweeps)
					{
						for (var ticks = 0; ticks <= duration; ticks++)
						{
							var now = ParticleBeamSweep.SweepOffset(ticks, duration, distance, amplitude, dirX, dirY);
							var then = Before(ticks, duration, distance, amplitude, vx, vy);
							var where = $"host {vx},{vy} tick {ticks} of {duration}";
							Assert.That((double)now.X, Is.EqualTo(then.X).Within(3), where);
							Assert.That((double)now.Y, Is.EqualTo(then.Y).Within(3), where);
						}
					}
				}
			}
		}
	}
}
