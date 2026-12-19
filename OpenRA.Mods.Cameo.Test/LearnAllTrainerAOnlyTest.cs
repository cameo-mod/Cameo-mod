#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Dev;

namespace OpenRA.Mods.Cameo.Test
{
	/// <summary>
	/// LEARN_COUNCIL step 5a, addendum 01 D7: the C# DEV trainer stays A-only. The map scope R and the learning council are stepped only by the offline fitter
	/// (tools/ai/learn_council_r.py, learn_council_resp.py), so the trainer must never grow a member that could be read as their mirror. Comments are allowed to
	/// name them (the class header says why); code is not.
	/// </summary>
	[TestFixture]
	public class LearnAllTrainerAOnlyTest
	{
		static readonly string[] Tokens = { "MapW", "Council", "Response", "Champion" };

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		/// <summary>The source with every comment line removed and every trailing line comment cut.</summary>
		static string CodeOnly(string source)
		{
			var lines = source.Split('\n')
				.Where(line =>
				{
					var trimmed = line.TrimStart();
					return !trimmed.StartsWith("//", StringComparison.Ordinal) && !trimmed.StartsWith("/*", StringComparison.Ordinal) && !trimmed.StartsWith("*", StringComparison.Ordinal);
				})
				.Select(line =>
				{
					var cut = line.IndexOf("//", StringComparison.Ordinal);
					return cut >= 0 ? line[..cut] : line;
				});
			return string.Join("\n", lines);
		}

		[Test]
		public void TheTrainerSourceHasNoMapOrCouncilMember()
		{
			var source = Source("mods/Cameo.Dev/LearnAllTrainer.cs");
			Assert.That(source, Does.Contain("public static class LearnAllTrainer"), "the right file was read");
			Assert.That(source, Does.Contain("addendum 01 D7"), "the class header says why the trainer is A-only");
			var code = CodeOnly(source);
			foreach (var token in Tokens)
				Assert.That(code.Contains(token, StringComparison.OrdinalIgnoreCase), Is.False, token);
		}

		[Test]
		public void TheCompiledTrainerHasNoMapOrCouncilMember()
		{
			const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
			foreach (var type in new[] { typeof(LearnAllTrainer), typeof(LearnAllStep) })
			{
				var names = type.GetMembers(All).Select(m => m.Name).Concat(type.GetNestedTypes(All).Select(t => t.Name)).ToList();
				Assert.That(names, Is.Not.Empty, type.Name);
				foreach (var name in names)
					foreach (var token in Tokens)
						Assert.That(name.Contains(token, StringComparison.OrdinalIgnoreCase), Is.False, $"{type.Name}.{name} ({token})");
			}
		}
	}
}
