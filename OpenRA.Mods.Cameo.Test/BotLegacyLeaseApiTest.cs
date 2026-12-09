#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenRA.Mods.Cameo.Test
{
	// CONSOLIDATE-FINISH slice L2, LEGACY-API-CLOSE (design CONSOLIDATE_FINISH_01_DESIGN_03 faf5c14b section 4; Sonnet review 985b80ee).
	// The two owner-only lease members (IBotUnitLeases.Release(actor, owner) and .Transfer(actor, newOwner, purpose, ticks)) are marked [Obsolete]. The COMPILER is
	// the caller pin: any call, on one line or many, with any owner expression, is warning CS0618, and the gate build must show 0 warnings. What a compiler cannot
	// stop is a caller that switches the warning off, so this test pins the files that may do that, by name. No behaviour change, no switch.
	[TestFixture]
	public sealed class BotLegacyLeaseApiTest
	{
		static readonly string Root = Path.Combine(AppContext.BaseDirectory, "source", "mods");

		// Every spelling that silences the obsolete warnings: CS0618 / 618 / 0618 (obsolete with a message) and CS0612 / 612 (obsolete without one),
		// alone or in a list, in a pragma or in a SuppressMessage attribute.
		static readonly Regex Silencer = new(@"#\s*pragma\s+warning\s+disable\b[^\n]*\b(CS)?0?61[28]\b|SuppressMessage\([^)]*\bCS061[28]\b", RegexOptions.Compiled);

		// A pragma that names no warning switches all of them off, the obsolete ones included.
		static readonly Regex BlanketSilencer = new(@"#\s*pragma\s+warning\s+disable\s*(//[^\n]*)?(\n|$)", RegexOptions.Compiled);

		static string Read(string path) => File.ReadAllText(path).Replace("\r\n", "\n");

		[Test]
		public void TheTwoLegacyMembersAreMarkedObsolete()
		{
			var text = Read(Path.Combine(Root, "CA", "Traits", "BotModules", "IBotUnitLeases.cs"));
			Assert.That(text, Does.Contain("[Obsolete(LegacyLeaseCall.Message)]\n\t\tvoid Release(Actor actor, string owner);"));
			Assert.That(text, Does.Contain("[Obsolete(LegacyLeaseCall.Message)]\n\t\tbool Transfer(Actor actor, string newOwner, BotLeasePurpose purpose, int durationTicks);"));
			Assert.That(text, Does.Not.Contain("public static bool Transfer(IBotUnitLeases leases"), "the static pass-through of the unconditional transfer is gone (R6 took its last caller)");
		}

		[Test]
		public void OnlyTheNamedFilesMaySilenceTheObsoleteWarning()
		{
			var allowed = new[]
			{
				Path.Combine("CA", "Traits", "BotModules", "BotMissionLease.cs"), // the seam: its row-off branches
				Path.Combine("CA", "Traits", "BotModules", "IBotUnitLeases.cs"), // the default members of an implementer without tokens
			};

			var dirs = new[] { "CA", "Cameo", "Fransbot" }.Select(d => Path.Combine(Root, d)).ToArray();
			foreach (var d in dirs)
				Assert.That(Directory.Exists(d), Is.True, d + " is in the test's source copy");

			var offenders = dirs
				.SelectMany(d => Directory.GetFiles(d, "*.cs", SearchOption.AllDirectories))
				.Where(f => Silencer.IsMatch(Read(f)) || BlanketSilencer.IsMatch(Read(f)))
				.Select(f => Path.GetRelativePath(Root, f))
				.OrderBy(f => f, StringComparer.Ordinal)
				.ToArray();

			Assert.That(offenders, Is.EqualTo(allowed.OrderBy(f => f, StringComparer.Ordinal).ToArray()),
				"a production file that silences CS0618/CS0612 can call the legacy lease members unseen; use BotMissionLease or a token overload instead");
		}

		[Test]
		public void TheSeamSilencesItOnceAndTheInterfaceOnlyAroundItsFallbacks()
		{
			var seam = Read(Path.Combine(Root, "CA", "Traits", "BotModules", "BotMissionLease.cs"));
			Assert.That(Silencer.Matches(seam).Count, Is.EqualTo(1));
			Assert.That(Regex.Matches(seam, @"#pragma warning restore CS0618").Count, Is.EqualTo(1));

			// Sonnet review a3721b96 C2: the seam's switch-off covers the whole class, so the legacy calls inside it are counted: three row-off releases
			// (End, EndExact, EndHeld) and the one row-off transfer (TakeFromCapture). A fifth call fails here.
			Assert.That(Regex.Matches(seam, @"leases\.Release\(actor, owner\);").Count, Is.EqualTo(3));
			Assert.That(Regex.Matches(seam, @"\.Release\(\s*[^,()]+,\s*[^,()]+\)").Count, Is.EqualTo(3), "no other two-argument release, on one line or many");
			Assert.That(Regex.Matches(seam, @"\.Transfer\(").Count, Is.EqualTo(1));
			Assert.That(seam, Does.Contain("return leases.Transfer(actor, newOwner, purpose, durationTicks);"));

			// C3: OpenRA.Mods.Cameo.Dev, .Unified and .Contracts are not scanned here; for them the compiler warning alone is the pin (the gate build runs with -warnaserror).
			var api = Read(Path.Combine(Root, "CA", "Traits", "BotModules", "IBotUnitLeases.cs"));
			Assert.That(Silencer.Matches(api).Count, Is.EqualTo(2));
			Assert.That(Regex.Matches(api, @"#pragma warning restore CS0618").Count, Is.EqualTo(2), "each switch-off is closed again, so the rest of the file is checked");
		}

		[Test]
		public void TheSilencerPatternCatchesEverySpelling()
		{
			foreach (var hit in new[]
			{
				"#pragma warning disable CS0618", "\t\t#pragma warning disable CS0618 // why", "#pragma warning disable 618", "#pragma warning disable 0618",
				"#pragma warning disable CS0612", "#pragma warning disable IDE0051, CS0618", "#pragma warning disable CS0618, CA1822", "# pragma  warning  disable CS0618",
				"[SuppressMessage(\"Compiler\", \"CS0618:Obsolete\")]",
			})
				Assert.That(Silencer.IsMatch(hit), Is.True, hit);

			foreach (var miss in new[]
			{
				"#pragma warning restore CS0618", "#pragma warning disable CS0162", "#pragma warning disable CA1618", "#pragma warning disable CS06180", "// CS0618 in a comment",
			})
				Assert.That(Silencer.IsMatch(miss), Is.False, miss);

			Assert.That(BlanketSilencer.IsMatch("#pragma warning disable\n"), Is.True);
			Assert.That(BlanketSilencer.IsMatch("#pragma warning disable // all\n"), Is.True);
			Assert.That(BlanketSilencer.IsMatch("#pragma warning disable CS0162\n"), Is.False);
		}
	}
}
