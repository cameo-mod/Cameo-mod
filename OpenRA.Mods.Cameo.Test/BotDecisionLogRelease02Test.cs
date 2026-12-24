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
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Cameo.Traits;

namespace OpenRA.Mods.Cameo.Test
{
	// PLAYTEST-PKG-01. The host checkbox defaults on only in DEV.
	[TestFixture]
	public sealed class BotDecisionLogRelease02Test
	{
		sealed class FakeSource : IBotDecisionSource
		{
			public int States;
			public int Switches;
			public bool Throw;

			public string ModuleId => "fake";

			public void DescribeSwitches(IBotDecisionSink sink, int tick)
			{
				Switches++;
				sink.Commit(BotDecisionLine.Begin("switch", tick, ModuleId).Str("name", "fake_row").Str("value", "on"));
			}

			public void DescribeState(IBotDecisionSink sink, int tick)
			{
				if (Throw)
					throw new InvalidOperationException("boom");

				States++;
				sink.Commit(BotDecisionLine.Begin("state", tick, ModuleId).Int("n", States));
			}
		}

		static string Source(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source", file)).Replace("\r\n", "\n");

		// The game registers the debug channel at start; the test host does not (the error record also writes a debug line).
		[OneTimeSetUp]
		public void DebugChannel() => Log.AddChannel("debug", null);

		[Test]
		public void OnlyTheHostOfALiveRegularGameWithTheBoxTickedLogs()
		{
			Assert.That(BotDecisionLogInstaller.ShouldStart(true, false, WorldType.Regular, false, false, true), Is.True);
			Assert.That(BotDecisionLogInstaller.ShouldStart(false, false, WorldType.Regular, false, false, true), Is.False, "box not ticked");
			Assert.That(BotDecisionLogInstaller.ShouldStart(true, true, WorldType.Regular, false, false, true), Is.False, "the DEV sink owns the log");
			Assert.That(BotDecisionLogInstaller.ShouldStart(true, false, WorldType.Shellmap, false, false, true), Is.False, "shellmap");
			Assert.That(BotDecisionLogInstaller.ShouldStart(true, false, WorldType.Regular, true, false, true), Is.False, "replay");
			Assert.That(BotDecisionLogInstaller.ShouldStart(true, false, WorldType.Regular, false, true, true), Is.False, "loading a save");
			Assert.That(BotDecisionLogInstaller.ShouldStart(true, false, WorldType.Regular, false, false, false), Is.False, "not the host");
		}

		[Test]
		public void TheSettingDefaultsOnOnlyInDevAndTheInstallerIsOnTheWorldActor()
		{
#if CAMEO_DEV_LOGGING
			Assert.That(new CameoDebugSettings().BotDecisionLog, Is.True);
#else
			Assert.That(new CameoDebugSettings().BotDecisionLog, Is.False);
#endif
			Assert.That(Source("packaging/world.yaml"), Does.Contain("\tCameoLogHub:\n\t# BDL-COMPLETE-01: the bot decision log, started only by the host's Settings > Advanced checkbox (off by default).\n\tBotDecisionLogInstaller:\n"));
		}

		[Test]
		public void TheInstallerNeedsNoLaunchArgument()
		{
			var installer = Source("mods/Cameo/Traits/BotDecisionLogInstaller.cs");
			Assert.That(installer, Does.Contain("Game.ModData?.GetSettings<CameoDebugSettings>()?.BotDecisionLog ?? false"));
			Assert.That(installer, Does.Contain("void INotifyCreated.Created(Actor self)"), "installed before any player actor exists, so no registration is lost");
			// The installer has two DEV-only blocks: the settings read in Created (Release installs no sink) and the FinalRecords rows (GATE3-RES-02).
			Assert.That(installer.Split("#if CAMEO_DEV_LOGGING").Length - 1, Is.EqualTo(2), "two DEV-only blocks: the settings read and the FinalRecords rows");
			Assert.That(installer, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tBotDecisionFinalRows.Write(world, sink, tick);\n#endif"));
			var dev = installer.Split("#if CAMEO_DEV_LOGGING")[1].Split("#else")[0];
			Assert.That(dev, Does.Contain("if (Game.ModData?.Manifest.Id == \"cameo-dev\")\n\t\t\t\t\treturn;\n\n\t\t\t\tvar settingOn = Game.ModData?.GetSettings<CameoDebugSettings>()?.BotDecisionLog ?? false;"));
			Assert.That(dev, Does.Contain("if (!ShouldStart(settingOn, false, world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))\n\t\t\t\t\treturn;"));
			Assert.That(dev, Does.Not.Contain("CameoDevArgs"));
			Assert.That(installer, Does.Contain("#else\n\t\t\t\t// USER rule"));
			Assert.That(installer, Does.Contain("var settingOn = false;\n\t\t\t\tif (!ShouldStart(settingOn, CameoDevArgs.IsEnabled(DevSwitchArg), world.Type, world.IsReplay, world.IsLoadingGameSave, Game.IsHost))\n\t\t\t\t\treturn;\n#endif"));
			Assert.That(installer.IndexOf("#if CAMEO_DEV_LOGGING", StringComparison.Ordinal), Is.GreaterThan(installer.IndexOf("void INotifyCreated.Created(Actor self)", StringComparison.Ordinal)), "the settings guard is inside Created");
		}

		[Test]
		public void PackageProbeRequiresDevManifestAndExplicitVerification()
		{
			var menu = Source("mods/Cameo/Widgets/Logic/CameoMainMenuLogic.cs");
			Assert.That(menu, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tif (CameoDevArgs.IsEnabled(\"Cameo.VerifyPlaytest\") && Game.ModData.Manifest.Id == \"cameo-dev\")\n\t\t\t\tGame.RunAfterDelay(500, () => VerifyPlaytest(widget));\n#endif"));
			Assert.That(menu, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\tstatic void VerifyPlaytest(Widget widget)"));
			Assert.That(menu, Does.Contain("box.IsChecked() && Game.ModData.GetSettings<CameoDebugSettings>().BotDecisionLog"));
		}

		[Test]
		public void ReleaseHasNoDecisionLogControlOrSink()
		{
			var widget = Source("mods/Cameo/Widgets/Logic/CameoAdvancedSettingsLogic.cs");
			Assert.That(widget, Does.Contain("#if CAMEO_DEV_LOGGING\n\t\t\tSettingsUtils.BindCheckboxPref(panel, \"BOTDECISIONLOG_CHECKBOX\", cameoDebugSettings, \"BotDecisionLog\");\n#else"), "the box is bound in DEV only");
			Assert.That(widget, Does.Contain("panel.Get(\"BOTDECISIONLOG_CHECKBOX_CONTAINER\").Parent.Visible = false;\n#endif"), "Release hides the row");
		}

		[Test]
		public void HeaderSwitchesStatesAndEndReachTheWriterInOrder()
		{
			var batches = new List<string>();
			var completed = 0;
			var sink = new BotDecisionLogSink(b => { batches.Add(b); return true; }, () => completed++);
			var source = new FakeSource();
			sink.Register(source);

			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t).Str("map_title", "m")));
			sink.Tick(2, _ => Assert.Fail("header twice"));
			sink.Tick(BotDecisionLogSchema.StatePeriodTicks, _ => { });
			sink.Finish(400, "game_over");
			sink.Finish(401, "disposed");

			var text = string.Concat(batches);
			// dump, tick and final_snapshot are the BDL-HARDEN-02 observability rows; the writer order of the rest is checked here.
			var kinds = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split("\"kind\":\"")[1].Split('"')[0])
				.Where(k => k is not ("dump" or "tick" or "final_snapshot" or "final_state")).ToArray();
			Assert.That(kinds, Is.EqualTo(new[] { "header", "switch", "state", "state", "end" }));
			Assert.That(text, Does.Contain("\"kind\":\"final_snapshot\""));
			Assert.That(source.Switches, Is.EqualTo(1));
			Assert.That(completed, Is.EqualTo(1), "Finish is idempotent and closes the file once");
			Assert.That(sink.Enabled, Is.False);
			Assert.That(text, Does.Contain("\"reason\":\"game_over\""));
		}

		[Test]
		public void ConsecutiveRefusalsPreserveSequenceOrderAndAccountForDroppedGapPrefixes()
		{
			var batches = new List<string>();
			var accept = true;
			var sink = new BotDecisionLogSink(b => { if (accept) batches.Add(b); return accept; }, () => { });
			sink.Tick(1, t => sink.Commit(BotDecisionLine.Begin("header", t)));
			accept = false;
			for (var tick = 2; tick <= 3; tick++)
			{
				sink.Commit(BotDecisionLine.Begin("decision", tick));
				sink.Tick(tick, _ => { });
			}

			accept = true;
			sink.Commit(BotDecisionLine.Begin("decision", 4));
			sink.Tick(4, _ => { });
			sink.Finish(5, "game_over");
			var lines = string.Concat(batches).Split('\n', StringSplitOptions.RemoveEmptyEntries);
			var sequences = new List<long>();
			foreach (var line in lines)
			{
				using var json = System.Text.Json.JsonDocument.Parse(line);
				sequences.Add(json.RootElement.GetProperty("seq").GetInt64());
			}

			// BDL-HARDEN-02: each tick also writes a tick record, so a refused tick drops two lines (its decision and its tick record).
			// Batch 1 (header, tick 1) = 1, 2. Refused: tick 2 and tick 3 (4 lines; gap prefix reserved 5, then 8). Batch 4 = gap 8,
			// decision 9, tick 10. Finish = final_snapshot 11, end 12.
			Assert.That(sequences, Is.EqualTo(new long[] { 1, 2, 8, 9, 10, 11, 12 }));
			Assert.That(lines[2], Does.Contain("\"kind\":\"gap\""));
			Assert.That(lines[2], Does.Contain("\"refused_batches\":2"));
			Assert.That(lines[2], Does.Contain("\"refused_lines\":4"));
			Assert.That(lines[2], Does.Contain("\"refused_gap_records\":1"));
			Assert.That(lines[6], Does.Contain("\"kind\":\"end\""));
		}

		[Test]
		public void ARefusedBatchLeavesAGapRecordAndAThrowingSourceAnErrorRecord()
		{
			var batches = new List<string>();
			var accept = false;
			var sink = new BotDecisionLogSink(b => { if (accept) batches.Add(b); return accept; }, () => { });
			var source = new FakeSource();
			sink.Register(source);
			sink.Tick(1, _ => { });
			accept = true;
			source.Throw = true;
			sink.Tick(BotDecisionLogSchema.StatePeriodTicks, _ => { });
			sink.Tick(BotDecisionLogSchema.StatePeriodTicks * 2, _ => { });

			var text = string.Concat(batches);
			Assert.That(text, Does.Contain("\"kind\":\"gap\""));
			Assert.That(text, Does.Contain("\"refused_batches\":1"));
			Assert.That(text.Split("\"kind\":\"error\"").Length - 1, Is.EqualTo(1), "a throwing source is reported once and skipped");
		}

		sealed class FaultingStream : MemoryStream
		{
			readonly bool failWrite;

			public FaultingStream(bool failWrite) => this.failWrite = failWrite;

			public override void Write(byte[] buffer, int offset, int count)
			{
				if (failWrite)
					throw new IOException("injected write failure");

				base.Write(buffer, offset, count);
			}

			protected override void Dispose(bool disposing)
			{
				base.Dispose(disposing);
				if (disposing && !failWrite)
					throw new IOException("injected close failure");
			}
		}

		static BotDecisionLogFileWriter WriterWithStream(Stream stream)
		{
			var ctor = typeof(BotDecisionLogFileWriter).GetConstructor(
				System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
				null, new[] { typeof(string), typeof(Stream) }, null);
			Assert.That(ctor, Is.Not.Null);
			return (BotDecisionLogFileWriter)ctor.Invoke(new object[] { "injected", stream });
		}

		[TestCase(true)]
		[TestCase(false)]
		public void WriterRejectsBatchesAfterAsynchronousFailure(bool failWrite)
		{
			var writer = WriterWithStream(new FaultingStream(failWrite));
			try
			{
				Assert.That(writer.TryWrite("first\n"), Is.True);
				if (!failWrite)
					writer.Complete();

				Assert.That(SpinWait.SpinUntil(() => writer.IsFaulted, TimeSpan.FromSeconds(5)), Is.True);
				Assert.That(writer.TryWrite("after-failure\n"), Is.False);
			}
			finally
			{
				writer.Complete();
			}
		}

		[Test]
		public void TheWriterAppendsOnItsOwnThreadAndNeverOverwrites()
		{
			var dir = Path.Combine(Path.GetTempPath(), "bdl-release-01-" + Guid.NewGuid().ToString("N"));
			try
			{
				var writer = BotDecisionLogFileWriter.Create(dir, "a.jsonl");
				Assert.That(writer.TryWrite("{\"kind\":\"header\"}\n"), Is.True);
				Assert.That(writer.TryWrite("{\"kind\":\"end\"}\n"), Is.True);
				writer.Complete();
				Assert.That(writer.TryWrite("late\n"), Is.False);

				var deadline = DateTime.UtcNow.AddSeconds(5);
				string text = null;
				while (DateTime.UtcNow < deadline)
				{
					try
					{
						using (var s = new FileStream(writer.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
						using (var r = new StreamReader(s))
							text = r.ReadToEnd();
						if (text.Contains("end"))
							break;
					}
					catch (IOException)
					{
					}

					Thread.Sleep(20);
				}

				Assert.That(text, Is.EqualTo("{\"kind\":\"header\"}\n{\"kind\":\"end\"}\n"));
				Assert.Throws<IOException>(() => BotDecisionLogFileWriter.Create(dir, "a.jsonl"));
			}
			finally
			{
				Thread.Sleep(50);
				try
				{
					Directory.Delete(dir, true);
				}
				catch (IOException)
				{
				}
			}
		}
	}
}
