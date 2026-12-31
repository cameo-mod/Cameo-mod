// NetHost: a dedicated server on the loopback address only, with a test map chosen by its title and computer players in the free slots, for the
// two-client network test. Usage:
//   dotnet NetHost.dll Engine.EngineDir=<engine> Engine.SupportDir=<folder> Game.Mod=cameo NetHost.Map=<map title> Server.ListenPort=<port>
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using OpenRA;
using OpenRA.Network;
using OpenRA.Server;
using OpenRA.Support;

static class NetHost
{
	static void Say(string text) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {text}");

	static int Main(string[] args)
	{
		var arguments = new Arguments(args);
		Platform.OverrideEngineDir(arguments.GetValue("Engine.EngineDir", null));
		Platform.OverrideSupportDir(arguments.GetValue("Engine.SupportDir", null));
		Log.AddChannel("debug", "dedicated-debug.log", true);
		Log.AddChannel("perf", "dedicated-perf.log", true);
		Log.AddChannel("server", "dedicated-server.log", true);
		Log.AddChannel("nat", "dedicated-nat.log", true);
		Log.AddChannel("geoip", "dedicated-geoip.log", true);

		Game.InitializeSettings(arguments);
		var settings = Game.Settings.Server;
		settings.AdvertiseOnline = false;
		settings.AdvertiseOnLocalNetwork = false;
		settings.RequireAuthentication = false;
		settings.RecordReplays = true;
		settings.EnableSyncReports = true;

		var paths = FieldLoader.GetValue<ImmutableArray<string>>("MOD_SEARCH_PATHS", Environment.GetEnvironmentVariable("MOD_SEARCH_PATHS"));
		var mods = new InstalledMods(paths, []);
		var modData = Game.ModData = new ModData(mods[arguments.GetValue("Game.Mod", "cameo")], mods);
		modData.MapCache.LoadPreviewImages = false;
		modData.MapCache.LoadMaps(modData);
		var title = arguments.GetValue("NetHost.Map", null);
		if (title != null)
			settings.Map = modData.MapCache.First(m => m.Title == title).Uid;

		// loopback only: nothing outside this PC can reach it, and Windows asks nothing on the desktop
		var server = new Server(new List<IPEndPoint> { new(IPAddress.Loopback, settings.ListenPort) }, settings, modData, ServerType.Dedicated);
		Say("server up on 127.0.0.1:" + settings.ListenPort + " map " + settings.Map);

		var deadline = DateTime.Now.AddMinutes(25);
		var started = false;
		while (DateTime.Now < deadline)
		{
			Thread.Sleep(2000);
			if (!started)
			{
				lock (server.LobbyInfo)
				{
					var humans = server.LobbyInfo.Clients.Where(c => c.Bot == null && c.Slot != null).OrderBy(c => c.Index).ToList();
					if (humans.Count < 2)
						continue;

					Connection Conn(Session.Client c) => server.Conns.First(x => server.GetClient(x) == c);
					var admin = humans.First(c => c.IsAdmin);
					var run = (string command, Session.Client by) => Say("lobby: " + command + " -> " + server.InterpretCommand(command, Conn(by)));
					run($"slot_bot Multi2 {admin.Index} medium", admin);
					run($"slot_bot Multi3 {admin.Index} medium", admin);
					run($"faction {humans[0].Index} usa", admin);
					run($"faction {humans[1].Index} gla", admin);
					foreach (var bot in server.LobbyInfo.Clients.Where(c => c.Bot != null).OrderBy(c => c.Slot).ToList())
						run($"faction {bot.Index} {(bot.Slot == "Multi2" ? "gla" : "usa")}", admin);
					// team 1: the USA player and the GLA computer player (allies see the real truck); the other two are alone
					run($"team {humans[0].Index} 1", admin);
					run($"team {humans[1].Index} 2", admin);
					foreach (var bot in server.LobbyInfo.Clients.Where(c => c.Bot != null).OrderBy(c => c.Slot).ToList())
						run($"team {bot.Index} {(bot.Slot == "Multi2" ? 1 : 3)}", admin);
					foreach (var c in humans)
						run("state Ready", c);
					run("startgame", admin);
					started = true;
				}
			}
			else if (server.State == ServerState.GameStarted && server.Conns.Count == 0)
			{
				Say("the match is over");
				break;
			}
		}

		Say(started ? "shutting down" : "shutting down: the match never started");
		server.Shutdown();
		return started ? 0 : 1;
	}
}
