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
using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Traits.BotModules;

namespace OpenRA.Mods.Cameo.Test
{
	// LEARN-ALL load time (Orchestrator, USER rule 11-30: one-time work at load, no lag after tick 10): the accepted snapshot is read ONCE in Created and held in memory.
	// No decision, refresh or seat read opens a file. LearnAllBotModule cannot be constructed without a world, so these are source pins in the style of the other LearnAll tests;
	// the pure resolver is covered by LearnAllSnapshotTest and LearnAllCoreTest.
	[TestFixture]
	public sealed class LearnAllLoadTest
	{
		const string ModulePath = "mods/Cameo/Traits/BotModules/LearnAll/LearnAllBotModule.cs";
		const string LoadStart = "\t\tLearnTable Load()\n";
		const string LoadEnd = "public string LoadStatus { get; private set; } = \"\";";

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		static string WithoutLoad(string module)
		{
			var start = module.IndexOf(LoadStart, StringComparison.Ordinal);
			var end = module.IndexOf(LoadEnd, start, StringComparison.Ordinal) + LoadEnd.Length;
			Assert.That(start, Is.GreaterThan(0), "Load() is present");
			Assert.That(end, Is.GreaterThan(start), "LoadStatus follows Load()");
			return module.Remove(start, end - start);
		}

		[Test]
		public void TheSnapshotIsLoadedOnceInCreatedAndNotOnTheFirstDecision()
		{
			var module = Source(ModulePath);

			Assert.That(module, Does.Contain("protected override void Created(Actor self)\n\t\t{\n\t\t\tbase.Created(self);\n\t\t\ttable = Load();\n\t\t}"));
			Assert.That(module, Does.Not.Contain("??= Load()"), "no lazy first-decision load");
			Assert.That(module.Split("Load()").Length - 1, Is.EqualTo(2), "Load() is declared once and called once (in Created)");
			Assert.That(module, Does.Contain("LearnTable table = new();"), "an empty table is the neutral initial value");
		}

		[Test]
		public void NoLearnAllCallOpensAFileAfterCreated()
		{
			var module = Source(ModulePath);
			var rest = WithoutLoad(module);

			foreach (var banned in new[] { ".Open(", ".Exists(", "ModData", "DefaultFileSystem", "FileSystem", "File.", "System.IO", "Stream", "LearnedFilePath", "MiniYaml.From" })
				Assert.That(rest, Does.Not.Contain(banned), "outside Load() the module must not touch a file: " + banned);

			var load = module.Substring(module.IndexOf(LoadStart, StringComparison.Ordinal));
			Assert.That(load.Split(".Open(").Length - 1, Is.EqualTo(1), "one open of the snapshot file");
			Assert.That(load.Split(".Exists(").Length - 1, Is.EqualTo(1), "one existence check");
			Assert.That(load.Split("DefaultFileSystem").Length - 1, Is.EqualTo(2), "only the two injected lambdas reach the filesystem");
		}

		[Test]
		public void TheModuleLoadsOnlyThroughTheGuardedLoaderSoNothingRunsOutsideTheTry()
		{
			var module = Source(ModulePath);
			var load = module.Substring(module.IndexOf(LoadStart, StringComparison.Ordinal));
			load = load.Substring(0, load.IndexOf(LoadEnd, StringComparison.Ordinal));

			Assert.That(load, Does.Contain("LearnAllLoader.Load(\n\t\t\t\t() => LearnedFilePath.Resolve(Info.LearnedFile),\n\t\t\t\tpath => Game.ModData.DefaultFileSystem.Exists(path),\n\t\t\t\tpath => Game.ModData.DefaultFileSystem.Open(path),\n\t\t\t\tInfo.LearnedFile);"),
				"path resolution, the existence check and the open are all delegates evaluated inside the loader's guard");

			// the lines outside the delegates touch no filesystem and no path
			var outside = load.Replace("() => LearnedFilePath.Resolve(Info.LearnedFile)", "").Replace("Game.ModData.DefaultFileSystem.Exists(path)", "").Replace("Game.ModData.DefaultFileSystem.Open(path)", "");
			foreach (var banned in new[] { "DefaultFileSystem", "LearnedFilePath", ".Exists(", ".Open(" })
				Assert.That(outside, Does.Not.Contain(banned), "nothing outside the delegates: " + banned);

			Assert.That(module.Split("PolicyHash").Length - 1, Is.EqualTo(3), "declared once and assigned once from the loader result (two names on that line)");
		}

		// ---- the guarded loader, with injected filesystem failures ----

		const string GoodYaml = "BotLearnAll:\n\tVersion: 1\n\tKnob@any__k:\n\t\tGlobal: 1200\n";

		sealed class TrackedStream : MemoryStream
		{
			public bool Disposed;
			public bool FailRead;

			public TrackedStream(byte[] bytes)
				: base(bytes) { }

			public override int Read(byte[] buffer, int offset, int count)
			{
				if (FailRead)
					throw new IOException("injected read failure");

				return base.Read(buffer, offset, count);
			}

			protected override void Dispose(bool disposing)
			{
				Disposed = true;
				base.Dispose(disposing);
			}
		}

		static LearnLoadResult Run(Func<string> resolve, Func<string, bool> exists, Func<string, Stream> open) => LearnAllLoader.Load(resolve, exists, open, "learn_all.yaml");

		// A DEV build writes one LEARN-SNAPSHOT-ERROR debug row per "error" load (LearnAllLoader.NoteError); the channel must exist in the test host.
		[OneTimeSetUp]
		public void DebugChannel() => Log.AddChannel("debug", null);

		static void AssertNeutral(LearnLoadResult result, string status)
		{
			Assert.That(result.Status, Is.EqualTo(status));
			Assert.That(result.PolicyHash, Is.EqualTo(""), "no identity for a table that was not loaded");
			Assert.That(result.Table, Is.Not.Null);
			Assert.That(result.Table.Find("any", "k"), Is.Null, "the empty neutral table");
		}

		[Test]
		public void AMissingFileIsMissingNotAnErrorAndIsNeverOpened()
		{
			var opened = false;
			var result = Run(() => "ai/learned/learn_all.yaml", _ => false, _ => { opened = true; return new MemoryStream(); });

			AssertNeutral(result, "missing");
			Assert.That(opened, Is.False);
		}

		[Test]
		public void APathResolutionFailureYieldsTheNeutralTableAndDoesNotThrow()
		{
			var existsCalled = false;
			var result = default(LearnLoadResult);
			Assert.DoesNotThrow(() => result = Run(() => throw new ArgumentException("injected bad path"), _ => { existsCalled = true; return true; }, _ => new MemoryStream()));

			AssertNeutral(result, "error");
			Assert.That(existsCalled, Is.False, "nothing is touched after a failed resolution");

			Assert.DoesNotThrow(() => result = Run(() => null, _ => throw new ArgumentNullException("path"), _ => new MemoryStream()), "a null path reaching the filesystem fails inside the guard");
			AssertNeutral(result, "error");
		}

		[Test]
		public void AnExistenceCheckFailureYieldsTheNeutralTableAndDoesNotThrow()
		{
			var result = default(LearnLoadResult);
			Assert.DoesNotThrow(() => result = Run(() => "p", _ => throw new IOException("injected package failure"), _ => new MemoryStream()));
			AssertNeutral(result, "error");
		}

		[Test]
		public void AMissingModDataFilesystemYieldsTheNeutralTable()
		{
			// the module's delegates dereference Game.ModData; with no mod loaded that is a NullReferenceException, which the guard must absorb
			object modData = null;
			var result = default(LearnLoadResult);
			Assert.DoesNotThrow(() => result = Run(() => "p", _ => modData.ToString().Length > 0, _ => new MemoryStream()));
			AssertNeutral(result, "error");
		}

		[Test]
		public void AnOpenOrReadFailureYieldsTheNeutralTableAndStillDisposesTheStream()
		{
			var result = default(LearnLoadResult);
			Assert.DoesNotThrow(() => result = Run(() => "p", _ => true, _ => throw new IOException("injected open failure")));
			AssertNeutral(result, "error");

			var stream = new TrackedStream(Bytes(GoodYaml)) { FailRead = true };
			Assert.DoesNotThrow(() => result = Run(() => "p", _ => true, _ => stream));
			AssertNeutral(result, "error");
			Assert.That(stream.Disposed, Is.True, "the stream is released on failure");
		}

		[Test]
		public void AGoodFileLoadsTheTableWithTheHashOfTheBytesItParsed()
		{
			var stream = new TrackedStream(Bytes(GoodYaml));
			var opened = new List<string>();
			var result = Run(() => "ai/learned/learn_all.yaml", _ => true, p => { opened.Add(p); return stream; });

			Assert.That(result.Status, Is.EqualTo("loaded"));
			Assert.That(result.Table.Find("any", "k"), Is.Not.Null);
			Assert.That(result.PolicyHash, Is.EqualTo(LearnAllPolicy.Hash(Bytes(GoodYaml))));
			Assert.That(opened, Is.EqualTo(new[] { "ai/learned/learn_all.yaml" }), "opened once, at the resolved path");
			Assert.That(stream.Disposed, Is.True);

			// LEARN_COUNCIL step 1 (Parse rule): a newer schema version loads its known keys (versions are additive only), with the identity of its bytes
			var other = "BotLearnAll:\n\tVersion: 999\n\tKnob@any__k:\n\t\tGlobal: 1200\n";
			var newer = Run(() => "p", _ => true, _ => new MemoryStream(Bytes(other)));
			Assert.That(newer.Status, Is.EqualTo("loaded"));
			Assert.That(newer.Table.Find("any", "k").Global, Is.EqualTo(1200), "a newer version = its known keys, never an empty table");
			Assert.That(newer.Table.FileVersion, Is.EqualTo(999));
			Assert.That(newer.PolicyHash, Is.EqualTo(LearnAllPolicy.Hash(Bytes(other))));
			Assert.That(LearnAllSnapshot.ParseText("").Find("any", "k"), Is.Null, "empty input = empty table");
		}

		[Test]
		public void AnUnreadableSnapshotIsAnErrorWithTheNeutralTableAndNoIdentity()
		{
			// LEARN_COUNCIL step 1 (Parse rule): bytes that parse but are not a readable snapshot are status "error", exactly as a failure (LearnAllLoader).
			foreach (var text in new[]
			{
				"", "Other:\n\tVersion: 1\n\tKnob@any__k:\n\t\tGlobal: 1200\n", "BotLearnAll:\n\tKnob@any__k:\n\t\tGlobal: 1200\n",
				"BotLearnAll:\n\tVersion: banana\n\tKnob@any__k:\n\t\tGlobal: 1200\n", "BotLearnAll:\n\tVersion: 0\n\tKnob@any__k:\n\t\tGlobal: 1200\n",
				"BotLearnAll:\n\tVersion: -4\n\tKnob@any__k:\n\t\tGlobal: 1200\n"
			})
			{
				var result = default(LearnLoadResult);
				Assert.DoesNotThrow(() => result = Run(() => "p", _ => true, _ => new MemoryStream(Bytes(text))), text);
				AssertNeutral(result, "error");
			}

			var loader = Source("mods/Cameo/Traits/BotModules/LearnAll/LearnAllLoader.cs");
			Assert.That(loader, Does.Contain("[System.Diagnostics.Conditional(\"CAMEO_DEV_LOGGING\")]\n\t\tstatic void NoteError(string sourceName, string reason)"), "the DEV error row compiles out of a release build");
			Assert.That(loader, Does.Contain("Log.Write(\"debug\", \"LEARN-SNAPSHOT-ERROR source=\" + sourceName + \" reason=\" + reason);"));
			Assert.That(loader.Split("NoteError(").Length - 1, Is.EqualTo(3), "declared once, called for an unreadable snapshot and for a failure");
		}

		// ---- CP113: the policy identity ----

		static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

		[Test]
		public void TheHashIsPlainSha256WithLineEndingsFoldedAndNothingElse()
		{
			Assert.That(LearnAllPolicy.Hash(Bytes("")), Is.EqualTo("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"));
			Assert.That(LearnAllPolicy.Hash(Bytes("abc")), Is.EqualTo("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"));
			Assert.That(LearnAllPolicy.Hash(null), Is.EqualTo(LearnAllPolicy.Hash(Bytes(""))), "null is the empty sequence");

			Assert.That(LearnAllPolicy.Hash(Bytes("a\r\nb\r\n")), Is.EqualTo(LearnAllPolicy.Hash(Bytes("a\nb\n"))), "a Windows checkout hashes like a Linux one");
			Assert.That(LearnAllPolicy.Hash(Bytes("a\rb")), Is.Not.EqualTo(LearnAllPolicy.Hash(Bytes("a\nb"))), "a lone CR is content, not a line ending");
			Assert.That(LearnAllPolicy.Hash(Bytes("a\r")), Is.Not.EqualTo(LearnAllPolicy.Hash(Bytes("a"))), "a trailing CR without LF is content");
			Assert.That(LearnAllPolicy.Hash(Bytes("a\nb")), Is.Not.EqualTo(LearnAllPolicy.Hash(Bytes("a\nc"))), "a changed byte changes the identity (same file name, new policy)");
			Assert.That(LearnAllPolicy.Hash(Bytes("x")), Does.Match("^[0-9a-f]{64}$"), "lower-case hex, 64 characters");
		}

		[Test]
		public void ComparePolicyNeverSubstitutesAMissingPolicySilently()
		{
			var a = LearnAllPolicy.Hash(Bytes("one"));
			var b = LearnAllPolicy.Hash(Bytes("two"));

			Assert.Multiple(() =>
			{
				Assert.That(LearnAllPolicy.ComparePolicy(a, a), Is.EqualTo(PolicyResume.Exact));
				Assert.That(LearnAllPolicy.ComparePolicy(a, b), Is.EqualTo(PolicyResume.Mismatch));
				Assert.That(LearnAllPolicy.ComparePolicy("", a), Is.EqualTo(PolicyResume.LegacyUnknown));
				Assert.That(LearnAllPolicy.ComparePolicy(null, a), Is.EqualTo(PolicyResume.LegacyUnknown));
				Assert.That(LearnAllPolicy.ComparePolicy(null, ""), Is.EqualTo(PolicyResume.LegacyUnknown), "no saved identity: no claim, whatever loaded");
				Assert.That(LearnAllPolicy.ComparePolicy(a, ""), Is.EqualTo(PolicyResume.Missing));
				Assert.That(LearnAllPolicy.ComparePolicy(a, null), Is.EqualTo(PolicyResume.Missing));
				Assert.That(LearnAllPolicy.ComparePolicy(a, a.ToUpperInvariant()), Is.EqualTo(PolicyResume.Mismatch), "ordinal: the hash is lower-case hex");
			});
		}

		// ---- CP115 (engine-free part): the required-complete record gate ----

		[Test]
		public void TheRecordGateAcceptsExactlyTheExpectedSetOnce()
		{
			var expected = new HashSet<int> { 1, 2, 3 };

			Assert.Multiple(() =>
			{
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { 3, 1, 2 }, expected), Is.True, "any order");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { 1, 2 }, expected), Is.False, "missing");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { 1, 2, 3, 4 }, expected), Is.False, "extra");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { 1, 2, 2, 3 }, expected), Is.False, "duplicate");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { 1, 2, 2 }, expected), Is.False, "duplicate and missing");
				Assert.That(SaveRecordGate.UniqueAndComplete(System.Array.Empty<int>(), expected), Is.False, "no records for a required set");
				Assert.That(SaveRecordGate.UniqueAndComplete(System.Array.Empty<int>(), new HashSet<int>()), Is.True, "nothing required, nothing present");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { 1 }, new HashSet<int>()), Is.False, "a record nobody expects");
				Assert.That(SaveRecordGate.UniqueAndComplete<int>(null, expected), Is.False);
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { 1, 2, 3 }, null), Is.False);
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "b", "a" }, new HashSet<string> { "a", "b" }), Is.True, "any key type");
			});
		}

		[Test]
		public void TheRecordGateUsesOneExplicitComparerEverywhere()
		{
			var ignoreCase = StringComparer.OrdinalIgnoreCase;

			Assert.Multiple(() =>
			{
				// the expected set's own comparer is irrelevant: only the argument decides
				var caseInsensitiveSet = new HashSet<string>(ignoreCase) { "A" };
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a" }, caseInsensitiveSet), Is.False, "default (ordinal) comparer: a is not A, whatever the set was built with");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a" }, caseInsensitiveSet, ignoreCase), Is.True, "explicit comparer: a is A");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a" }, new[] { "A" }, ignoreCase), Is.True, "any expected collection");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a" }, new HashSet<string> { "A" }), Is.False);

				// equivalent keys are the same key
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a", "A" }, new[] { "A" }, ignoreCase), Is.False, "duplicate-equivalent actual keys");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a" }, new[] { "A", "a" }, ignoreCase), Is.True, "duplicate-equivalent expected keys are one required key");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a", "B" }, new[] { "A", "b" }, ignoreCase), Is.True);
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a" }, new[] { "A", "b" }, ignoreCase), Is.False, "missing under the comparer");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a", "c" }, new[] { "A" }, ignoreCase), Is.False, "extra under the comparer");
				Assert.That(SaveRecordGate.UniqueAndComplete(new[] { "a", "a" }, new[] { "a" }), Is.False, "plain duplicate, default comparer");
			});
		}
	}
}
