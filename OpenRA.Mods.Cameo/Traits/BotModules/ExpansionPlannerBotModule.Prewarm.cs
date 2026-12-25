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
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	public partial class ExpansionPlannerBotModule
	{
		static readonly object botPrewarmLock = new();
		static bool botPrewarmAttempted;

		// JIT-WARM-01: one-time JIT of the bot code belongs in the loading screen (USER perf rule). Called from the planner's WorldLoaded.
		void PrewarmPlannerMethods()
		{
#if CAMEO_DEV_LOGGING
			var loadStart = LoadCacheSpanDev.Begin();
#endif
			PrewarmBotMethods(world);
#if CAMEO_DEV_LOGGING
			LoadCacheSpanDev.End(world, "bot_prewarm", loadStart);
#endif
		}

		// Run once per process, when the world has a bot. Method bodies are compiled only: no gameplay method is invoked and no game state is read.
		static void PrewarmBotMethods(World w)
		{
			if (w.IsReplay)
				return;

#if CAMEO_DEV_LOGGING
			// Measurement only: CAMEO_NO_BOT_PREWARM=1 loads without the warm-up, for the with/without pair.
			if (Environment.GetEnvironmentVariable("CAMEO_NO_BOT_PREWARM") == "1")
				return;
#endif
			lock (botPrewarmLock)
			{
				if (botPrewarmAttempted)
					return;

				try
				{
					// Roots: the bot host and the bot tick traits of the bot players. Everything else is reached from their code.
					var roots = w.Players.Where(p => p.IsBot)
						.SelectMany(p => p.PlayerActor.TraitsImplementing<IBotTick>().Cast<object>().Concat(p.PlayerActor.TraitsImplementing<IBot>()))
						.Select(t => t.GetType()).Distinct().ToArray();
					if (roots.Length == 0)
						return;

					botPrewarmAttempted = true;
					var walk = new BotCodeWalk();
					walk.PrepareNamed(roots);
					walk.PrepareRest(roots);
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(w))
						Log.Write("debug", walk.Report(roots.Length));
#endif
				}
				catch (Exception e)
				{
					_ = e;
#if CAMEO_DEV_LOGGING
					if (OpenRA.Mods.CA.Traits.CameoTelemetry.Enabled(w))
						Log.Write("debug", "Bot prewarm unavailable: " + e.GetType().Name);
#endif
				}
			}
		}

		// JIT-WARM-02: PrepareMethod alone can skip a virtual or interface method whose call slot was never filled (.NET 10 runtime source, IsPointingToPrestub).
		// Asking for the function pointer fills the slot and runs nothing. A method that has code already is not compiled again.
		internal static void CompileSlot(MethodBase method, RuntimeTypeHandle[] typeArguments)
		{
			method.MethodHandle.GetFunctionPointer();
			if (typeArguments.Length == 0)
				RuntimeHelpers.PrepareMethod(method.MethodHandle);
			else
				RuntimeHelpers.PrepareMethod(method.MethodHandle, typeArguments);
		}

		sealed class BotCodeWalk
		{
			// Clamps on the walk, not behaviour. The mod's own methods and their call slots go first and are cut by neither MethodCap nor a time limit;
			// their clamp only stops a runaway. OutsideDepth is how far the walk follows calls outside the mod assemblies.
			const int OutsideDepth = 3;
			const int MethodCap = 40000;
			const int NamedClamp = 100000;
			const double LoadSeconds = 5;

			// JIT-WARM-03: the engine and framework part of the named paths starts no method after this many seconds of the whole walk.
			// The time from here to SlotSeconds belongs to the call slots of that part, so the stop never costs the slots.
			const double OutsideSeconds = 8.5;

			// The slot pass over the engine and framework methods starts no method after this many seconds of the whole walk.
			const double SlotSeconds = 10;

			const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic |
				BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

			static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
				.Where(f => f.FieldType == typeof(OpCode))
				.Select(f => (OpCode)f.GetValue(null))
				.ToDictionary(op => unchecked((ushort)op.Value));

			static readonly Dictionary<Assembly, bool> ModAssemblies = new();

			readonly Queue<(MethodBase Method, int Depth)> pending = new();

			// JIT-WARM-03: the mod's own methods, always taken before the engine and framework methods in pending.
			readonly Queue<(MethodBase Method, int Depth)> ownPending = new();
			readonly Dictionary<(IntPtr Method, RuntimeTypeHandle Type), int> methods = new();
			readonly Dictionary<Type, int> types = new();
			readonly HashSet<(IntPtr Method, RuntimeTypeHandle Type)> prepared = new();
			readonly Stopwatch clock = Stopwatch.StartNew();

			// JIT-WARM-02: the virtual methods of the walk, in its order; the mod's own first.
			readonly List<(MethodBase Method, RuntimeTypeHandle[] TypeArguments)> ownSlots = new();
			readonly List<(MethodBase Method, RuntimeTypeHandle[] TypeArguments)> otherSlots = new();
			int ownSlotsFilled;
			int otherSlotsFilled;

			// JIT-WARM-03: true while only the mod's own methods and slots are taken; the others wait in pending.
			bool ownOnly;
			bool optional;

#if CAMEO_DEV_LOGGING
			readonly List<(string Family, MethodBase Method)> named = new();
			readonly List<string> missing = new();
			readonly long jitMethodsStart = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
			readonly TimeSpan jitTimeStart = System.Runtime.JitInfo.GetCompilationTime(currentThread: true);
			int namedPrepared;
			int namedFailed;
			double namedMs;
			int namedCut;
			int namedCutMod;
			long slotJit;
			double slotMs;
			int namedOwn;
			int namedLeft;
#endif

			public int Failed { get; private set; }
			public int RootsFailed { get; private set; }
			public string Stopped { get; private set; } = "none";

			static bool IsModType(Type type)
			{
				var assembly = type.Assembly;
				if (ModAssemblies.TryGetValue(assembly, out var own))
					return own;

				// By name: the Generals pack is an assembly of its own and can be missing.
				var name = assembly.GetName().Name;
				own = name.StartsWith("OpenRA.Mods.CA", StringComparison.Ordinal)
					|| name.StartsWith("OpenRA.Mods.Cameo", StringComparison.Ordinal)
					|| name.StartsWith("OpenRA.Mods.Generals", StringComparison.Ordinal);
				ModAssemblies[assembly] = own;
				return own;
			}

			// JIT-WARM-03: the mod's own methods have room above the clamp of the others, so those can never push a bot method out.
			int Limit(Type type) => optional ? MethodCap : IsModType(type) ? 2 * NamedClamp : NamedClamp;

			// An OpenRA type, or a framework type or array built over one (List<CPos>): the framework images hold no compiled code for those.
			static bool Involves(Type type) =>
				type.Assembly.GetName().Name.StartsWith("OpenRA.", StringComparison.Ordinal)
				|| (type.HasElementType && Involves(type.GetElementType()))
				|| (type.IsGenericType && type.GetGenericArguments().Any(Involves));

			static IEnumerable<MethodBase> Ticks(Type[] roots, Type module) =>
				roots.Where(module.IsAssignableFrom).SelectMany(t => t.GetInterfaceMap(typeof(IBotTick)).TargetMethods);

			// The paths that must be warm: crawl ranking through the legality calls, the squad manager tick and the base builder tick (economy).
			public void PrepareNamed(Type[] roots)
			{
				Name("rank", () =>
				{
					var manager = typeof(OpenRA.Mods.CA.Traits.BaseBuilderBotModuleCA).Assembly.GetType("OpenRA.Mods.CA.Traits.BaseBuilderQueueManagerCA");
					return manager == null ? Enumerable.Empty<MethodBase>() : manager.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
						.Append(manager)
						.SelectMany(t => t.GetMethods(Declared))
						.Where(m => m.Name == "RankReady" || m.Name.StartsWith("<RankReady>", StringComparison.Ordinal));
				});
				Name("legality", () => typeof(BuildingUtils).GetMethods(Declared)
					.Where(m => m.Name == nameof(BuildingUtils.CanPlaceBuilding))
					.Concat(typeof(BuildingInfo).GetMethods(Declared).Where(m => m.Name == nameof(BuildingInfo.IsCloseEnoughToBase))));
				Name("scan", () => typeof(OpenRA.Mods.CA.Traits.PlaceAnywhereCA).GetMethods(Declared)
					.Where(m => m.Name == nameof(OpenRA.Mods.CA.Traits.PlaceAnywhereCA.Scan)));
				Name("refinery-gap", () => typeof(OpenRA.Mods.CA.Traits.RefineryGapSearch).GetMethods(Declared)
					.Where(m => m.Name == nameof(OpenRA.Mods.CA.Traits.RefineryGapSearch.Step)));
				Name("squad", () => Ticks(roots, typeof(OpenRA.Mods.CA.Traits.SquadManagerBotModuleCA)));
				Name("econ", () => Ticks(roots, typeof(OpenRA.Mods.CA.Traits.BaseBuilderBotModuleCA)));
				Name("sweep-water", () => typeof(OpenRA.Mods.CA.AIUtils).GetMethods(Declared)
					.Where(m => m.Name is nameof(OpenRA.Mods.CA.AIUtils.IsAreaAvailable) or nameof(OpenRA.Mods.CA.AIUtils.OwnedAreaCells))
					.SelectMany(m => new[] { m.MakeGenericMethod(typeof(BaseProvider)), m.MakeGenericMethod(typeof(GivesBuildableArea)) }));
				// PERF-MODULES-01: interface dispatch is invisible to Follow. Seed the concrete
				// ticks and first replan before optional discovery can hit its time limit.
				Name("replan", () => typeof(ExpansionPlannerBotModule).GetMethods(Declared)
					.Where(m => m.Name == nameof(ExpansionPlannerBotModule.Replan)));
				Name("planner", () => Ticks(roots, typeof(ExpansionPlannerBotModule)));
				Name("units", () => Ticks(roots, typeof(OpenRA.Mods.CA.Traits.UnitBuilderBotModuleCA)));
				Name("master", () => Ticks(roots, typeof(MasterAiBotModule)));
				Name("engineer", () => Ticks(roots, typeof(EngineerBotModule)));
				Name("garrison", () => Ticks(roots, typeof(GarrisonContestBotModule)));
				Name("staging", () => Ticks(roots, typeof(ArmyStagingBotModule)));
				Name("harvester", () => Ticks(roots, typeof(OpenRA.Mods.CA.Traits.HarvesterBotModuleCA)));
				Name("style", () => Ticks(roots, typeof(ObservedStyleBotModule)));
				Name("engagement", () => Ticks(roots, typeof(EngagementLogBotModule)));
				Name("siege", () => Ticks(roots, typeof(OpenRA.Mods.CA.Traits.SiegeEvaluatorBotModule)));
				Name("crates", () => Ticks(roots, typeof(OpenRA.Mods.Cameo.Traits.CratePickupBotModule)));
				Name("scout", () => Ticks(roots, typeof(ScoutBotModule)));
				Name("tactical", () => Ticks(roots, typeof(TacticalMapBotModule)));
				Name("unit-repair", () => Ticks(roots, typeof(UnitRepairBotModule)));

				// The bot ticks of the Generals pack, only when it is loaded: a mod without it must not report a missing family.
				var pack = roots.Where(t => t.Assembly.GetName().Name.StartsWith("OpenRA.Mods.Generals", StringComparison.Ordinal)).ToArray();
				if (pack.Length > 0)
					Name("generals", () => Ticks(pack, typeof(IBotTick)));

				// PERF-LOOP-JIT-01: every method marked AggressiveOptimization in these types. .NET compiles such a method fully the first time and never again,
				// so it must be compiled here: without the warm-up its whole compile would fall into play. One of them is called through an interface, which Follow cannot see.
				Name("loops", () => new[]
					{
						typeof(ExpansionPlannerBotModule), typeof(TeamResourceBoard), typeof(ExpansionTelemetry),
						typeof(OpenRA.Mods.CA.Traits.BaseBuilderQueueEvalCA), typeof(OpenRA.Mods.CA.Traits.RefineryFlushSites),
						typeof(OpenRA.Mods.CA.Traits.BaseBuilderQueueManagerCA), typeof(OpenRA.Mods.CA.Traits.UnitBuilderBotModuleCA),
						typeof(SpacingAdvisorBotModule), typeof(TacticalFlood)
					}
					.SelectMany(t => t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).Append(t))
					.SelectMany(t => t.GetMethods(Declared).Concat<MethodBase>(t.GetConstructors(Declared)))
					.Select(Closed)
					.Where(m => (m.MethodImplementationFlags & MethodImplAttributes.AggressiveOptimization) != 0));

				// JIT-WARM-03: the mod's own methods and their call slots first. Then the engine and framework methods, own code found on that way,
				// and last the slots of both. A stop of the engine and framework part can so never skip a method or slot of the bot code.
				ownOnly = true;
				Drain();
				PrepareSlots();
				ownOnly = false;
				Drain();
#if CAMEO_DEV_LOGGING
				namedPrepared = prepared.Count;
				namedFailed = Failed;
				namedMs = clock.Elapsed.TotalMilliseconds - slotMs;
#endif
				PrepareSlots();
			}

			// The one marked generic method, TacticalFlood.AccessBeyond, as the game calls it: over the live terrain view.
			static MethodBase Closed(MethodBase method) =>
				method.DeclaringType == typeof(TacticalFlood) && method is MethodInfo { IsGenericMethodDefinition: true } open
					&& (method.MethodImplementationFlags & MethodImplAttributes.AggressiveOptimization) != 0
						? open.MakeGenericMethod(typeof(TacticalTerrainView)) : method;

			// Everything else the roots reach. Each root on its own, so one failure does not lose the others.
			public void PrepareRest(Type[] roots)
			{
				optional = true;
				foreach (var root in roots)
				{
					try
					{
						AddType(root, 0);
					}
					catch (Exception e)
					{
						_ = e;
						RootsFailed++;
					}
				}

				Drain();
			}

			// One named family. A family that fails or resolves to nothing is reported as missing; the others still run.
			void Name(string family, Func<IEnumerable<MethodBase>> resolve)
			{
				try
				{
					var found = resolve().ToArray();
					foreach (var method in found)
						Add(method, 0);
#if CAMEO_DEV_LOGGING
					foreach (var method in found)
						named.Add((family, method));

					if (found.Length == 0)
						missing.Add(family);
#endif
				}
				catch (Exception e)
				{
					_ = e;
					RootsFailed++;
#if CAMEO_DEV_LOGGING
					missing.Add(family);
#endif
				}
			}

			// Every method of a type the code constructs. Closures, local functions and iterators are members or nested types.
			void AddType(Type type, int depth)
			{
				if (type == null || type.ContainsGenericParameters || depth > OutsideDepth || !Involves(type)
					|| (types.TryGetValue(type, out var seen) && depth >= seen))
					return;

				types[type] = depth;

				// JIT-WARM-03: an engine or framework type brings only its virtual methods, which Follow can miss. Follow finds the others at their call.
				// Taking every method of each List<T> and Dictionary<K, V> can fill the clamp before all bot code is found.
				var own = IsModType(type);
				foreach (var method in type.GetMethods(Declared))
					if (own || method.IsVirtual)
						Add(method, depth);

				if (!own)
					return;

				foreach (var constructor in type.GetConstructors(Declared))
					if (!constructor.IsStatic)
						Add(constructor, depth);

				foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
					AddType(nested, depth);

				if (type.BaseType != null && IsModType(type.BaseType))
					AddType(type.BaseType, depth);
			}

			// A method met again closer to the mod code is queued again, so its callees are followed from the smaller depth.
			void Add(MethodBase method, int depth)
			{
				var type = method?.DeclaringType;
				if (type == null || type.ContainsGenericParameters || method.IsAbstract || method.ContainsGenericParameters)
					return;

				var key = (method.MethodHandle.Value, type.TypeHandle);
				if (methods.TryGetValue(key, out var seen))
				{
					if (depth >= seen)
						return;
				}
				else if (methods.Count >= Limit(type))
				{
					if (Stopped == "none" && (optional || IsModType(type)))
						Stopped = optional ? "count" : "named_clamp";
#if CAMEO_DEV_LOGGING
					if (!optional)
					{
						namedCut++;
						if (IsModType(type))
							namedCutMod++;
					}
#endif
					return;
				}

				methods[key] = depth;
				(IsModType(type) ? ownPending : pending).Enqueue((method, depth));
			}

			// Breadth first: what is closest to the starting methods is compiled first; the mod's own methods before all others.
			void Drain()
			{
				while (ownPending.Count + (ownOnly ? 0 : pending.Count) > 0)
				{
					if (optional && clock.Elapsed.TotalSeconds >= LoadSeconds)
					{
						Stopped = "time";
						ownPending.Clear();
						pending.Clear();
						return;
					}

					var own = ownPending.Count > 0;
					if (!own && clock.Elapsed.TotalSeconds >= OutsideSeconds)
					{
#if CAMEO_DEV_LOGGING
						namedLeft = pending.Count;
#endif
						pending.Clear();
						return;
					}

					var (method, depth) = (own ? ownPending : pending).Dequeue();
					try
					{
						// No body: extern or runtime-provided, nothing for the JIT here.
						var body = method.GetMethodBody()?.GetILAsByteArray();
						if (body == null)
							continue;

						var typeArguments = method.DeclaringType.GetGenericArguments();
						var methodArguments = method is MethodInfo info && info.IsGenericMethod ? info.GetGenericArguments() : Type.EmptyTypes;

						// At the count clamp nothing more can be added, so discovery stops too.
						if (depth <= OutsideDepth && methods.Count < Limit(method.DeclaringType))
							Follow(method.Module, body, typeArguments, methodArguments, depth);

						var key = (method.MethodHandle.Value, method.DeclaringType.TypeHandle);
						if (prepared.Contains(key))
							continue;

						if (typeArguments.Length + methodArguments.Length == 0)
							RuntimeHelpers.PrepareMethod(method.MethodHandle);
						else
							RuntimeHelpers.PrepareMethod(method.MethodHandle,
								typeArguments.Concat(methodArguments).Select(t => t.TypeHandle).ToArray());

						prepared.Add(key);
#if CAMEO_DEV_LOGGING
						if (!optional && own)
							namedOwn++;
#endif
						if (method.IsVirtual && methodArguments.Length == 0)
							(IsModType(method.DeclaringType) ? ownSlots : otherSlots).Add((method, typeArguments.Select(t => t.TypeHandle).ToArray()));
					}
					catch (Exception e)
					{
						// One method that cannot be prepared must not stop the load or the walk.
						_ = e;
						Failed++;
					}
				}
			}

			// JIT-WARM-02: the second pass over the virtual methods, each list from where it stopped. The mod's own slots have no time limit;
			// the others stop at SlotSeconds, and what is left compiles at its first call, as before.
			void PrepareSlots()
			{
				FillSlots(ownSlots, ref ownSlotsFilled, double.MaxValue);
				if (!ownOnly)
					FillSlots(otherSlots, ref otherSlotsFilled, SlotSeconds);
			}

			void FillSlots(List<(MethodBase Method, RuntimeTypeHandle[] TypeArguments)> slots, ref int filled, double untilSeconds)
			{
#if CAMEO_DEV_LOGGING
				var jitStart = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
				var msStart = clock.Elapsed.TotalMilliseconds;
#endif
				while (filled < slots.Count && clock.Elapsed.TotalSeconds < untilSeconds)
				{
					var (method, typeArguments) = slots[filled++];
					try
					{
						CompileSlot(method, typeArguments);
					}
					catch (Exception e)
					{
						// One method that cannot be prepared must not stop the load or the pass.
						_ = e;
						Failed++;
					}
				}
#if CAMEO_DEV_LOGGING
				slotJit += System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - jitStart;
				slotMs += clock.Elapsed.TotalMilliseconds - msStart;
#endif
			}

			void Follow(Module module, byte[] body, Type[] typeArguments, Type[] methodArguments, int depth)
			{
				for (var index = 0; index < body.Length;)
				{
					ushort value = body[index++];
					if (value == 0xfe && index < body.Length)
						value = (ushort)(0xfe00 | body[index++]);

					if (!Codes.TryGetValue(value, out var op))
						return;

					var length = OperandLength(op.OperandType, body, index);
					if (length < 0 || length > body.Length - index)
						return;

					if (op.OperandType == OperandType.InlineMethod)
					{
						try
						{
							var callee = module.ResolveMethod(BitConverter.ToInt32(body, index), typeArguments, methodArguments);
							var type = callee.DeclaringType;
							if (type != null && (Involves(type)
								|| (callee is MethodInfo generic && generic.IsGenericMethod && generic.GetGenericArguments().Any(Involves))))
							{
								var next = IsModType(type) ? 0 : depth + 1;
								if (op == OpCodes.Newobj)
									AddType(type, next);

								Add(callee, next);
							}
						}
						catch (Exception e)
						{
							_ = e;
							Failed++;
						}
					}

					index += length;
				}
			}

#if CAMEO_DEV_LOGGING
			// Coverage of the named paths as prepared/found per family, and what the whole walk really compiled.
			public string Report(int roots)
			{
				bool Ready(MethodBase method) => method.DeclaringType != null && !method.ContainsGenericParameters
					&& !method.DeclaringType.ContainsGenericParameters && prepared.Contains((method.MethodHandle.Value, method.DeclaringType.TypeHandle));

				var families = string.Join(" ", named.GroupBy(n => n.Family).Select(g => $"{g.Key}={g.Count(n => Ready(n.Method))}/{g.Count()}"));
				var absent = string.Join(",", missing.Concat(named.Where(n => !Ready(n.Method)).Select(n => n.Family)).Distinct());
				var jitMethods = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - jitMethodsStart;
				var jitMs = (System.Runtime.JitInfo.GetCompilationTime(currentThread: true) - jitTimeStart).TotalMilliseconds;
				return $"BOT-PREWARM roots={roots} root_failed={RootsFailed} named={namedPrepared} named_failed={namedFailed} named_ms={namedMs:F0} " +
					$"{families} missing={(absent.Length == 0 ? "none" : absent)} methods={prepared.Count} failed={Failed} stopped={Stopped} " +
					$"ms={clock.Elapsed.TotalMilliseconds:F0} jit_methods={jitMethods} jit_ms={jitMs:F0} " +
					$"slots_mod={ownSlots.Count} slots_other={otherSlots.Count} slots_done={ownSlotsFilled + otherSlotsFilled} slot_jit={slotJit} slot_ms={slotMs:F0} " +
					$"named_cut={namedCut} named_cut_mod={namedCutMod} named_own={namedOwn} named_left={namedLeft}";
			}
#endif

			static int OperandLength(OperandType operand, byte[] bytes, int offset)
			{
				switch (operand)
				{
					case OperandType.InlineNone: return 0;
					case OperandType.ShortInlineBrTarget:
					case OperandType.ShortInlineI:
					case OperandType.ShortInlineVar: return 1;
					case OperandType.InlineVar: return 2;
					case OperandType.InlineI8:
					case OperandType.InlineR: return 8;
					case OperandType.InlineSwitch:
						if (bytes.Length - offset < 4)
							return -1;
						var count = BitConverter.ToInt32(bytes, offset);
						return count < 0 || count > (bytes.Length - offset - 4) / 4 ? -1 : 4 + 4 * count;
					case OperandType.InlineBrTarget:
					case OperandType.InlineField:
					case OperandType.InlineI:
					case OperandType.InlineMethod:
					case OperandType.InlineSig:
					case OperandType.InlineString:
					case OperandType.InlineTok:
					case OperandType.InlineType:
					case OperandType.ShortInlineR: return 4;
					default: return -1;
				}
			}
		}
	}
}
