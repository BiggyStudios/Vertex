using System.Reflection;
using System.Text;

namespace Vertex.Networking
{
    public static partial class NetworkScene
    {
        // ---------------------------------------------------------------- RPCs

        /// <summary>
        /// Who called the <see cref="RpcAttribute"/> method running now (<see cref="Network.LocalPeer"/> for a call made on
        /// this machine): the transport vouches for it, so a host can trust it to let one player do what others can't.
        /// </summary>
        public static PeerId RpcSender { get; private set; }

        private sealed record RpcMethod(MethodInfo Method, ParameterInfo[] Parameters, SendMode Mode);

        private static readonly Dictionary<(Type, string), RpcMethod?> _rpcs = new();

        /// <summary>
        /// Calls <paramref name="method"/> (marked <see cref="RpcAttribute"/>) of <paramref name="component"/> with
        /// <paramref name="args"/> on the machines it's <paramref name="to"/>: the same component, on the same object, on
        /// each of them. The component must be on a <see cref="NetworkObject"/> or under one. Offline, it runs here unless
        /// it's for <see cref="NetworkTarget.Others"/>.
        /// </summary>
        public static void Rpc(Component component, string method, NetworkTarget to, params object?[] args)
        {
            RpcMethod rpc = RpcOf(component.GetType(), method)
                ?? throw new ArgumentException($"{component.GetType().Name} has no method {method} marked [Rpc]");
            if (args.Length != rpc.Parameters.Length)
            {
                throw new ArgumentException($"{component.GetType().Name}.{method} takes {rpc.Parameters.Length} values, not {args.Length}");
            }

            NetworkObject networked = NetworkObject.Above(component)
                ?? throw new InvalidOperationException($"{component.GetType().Name}.{method} is an RPC, so {component.GameObject.Name} needs a Network Object on it or above it");

            bool here = Route(to, networked, () => RpcBytes(networked, component, method, args), rpc.Mode);
            if (here) Call(component, rpc, args, Network.InSession ? Network.LocalPeer : default);
        }

        private static RpcMethod? RpcOf(Type type, string name)
        {
            if (_rpcs.TryGetValue((type, name), out RpcMethod? known)) return known;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo? method = type.GetMethods(flags).FirstOrDefault(m => m.Name == name && m.GetCustomAttribute<RpcAttribute>() != null);
            RpcMethod? rpc = null;
            if (method != null)
            {
                ParameterInfo[] parameters = method.GetParameters();
                if (parameters.FirstOrDefault(p => !NetworkValues.CanSend(p.ParameterType)) is { } bad)
                {
                    throw new InvalidOperationException($"{type.Name}.{name} is an RPC, but its {bad.Name} (a {bad.ParameterType.Name}) can't go over the network");
                }

                rpc = new RpcMethod(method, parameters, method.GetCustomAttribute<RpcAttribute>()!.Mode);
            }

            return _rpcs[(type, name)] = rpc;
        }

        private static byte[] RpcBytes(NetworkObject networked, Component component, string method, object?[] args)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8);
            (uint type, byte nth) = networked.KeyOf(component);
            writer.Write(RpcMessage);
            writer.Write(networked.NetworkId);
            writer.Write(type);
            writer.Write(nth);
            writer.Write(method);
            writer.Write((byte)args.Length);
            foreach (object? arg in args) NetworkValues.Write(writer, arg);
            writer.Flush();
            return stream.ToArray();
        }

        private static void ReceiveRpc(PeerId from, byte[] data)
        {
            using var reader = new BinaryReader(new MemoryStream(data, 1, data.Length - 1), Encoding.UTF8);
            uint id = reader.ReadUInt32();
            uint type = reader.ReadUInt32();
            byte nth = reader.ReadByte();
            string method = reader.ReadString();
            var args = new object?[reader.ReadByte()];
            for (int i = 0; i < args.Length; i++) args[i] = NetworkValues.Read(reader);

            // A call on an object this machine no longer has is dropped, as are calls to methods that aren't RPCs.
            if (Find(id)?.PartWithKey(type, nth) is not { } component || component.GameObject.IsDestroyed) return;
            if (RpcOf(component.GetType(), method) is not { } rpc || rpc.Parameters.Length != args.Length)
            {
                Log.Warning($"{Network.GetName(from)} called {component.GetType().Name}.{method}, which isn't an RPC taking {args.Length} values here");
                return;
            }

            Call(component, rpc, args, from);
        }

        private static void Call(Component component, RpcMethod rpc, object?[] args, PeerId sender)
        {
            PeerId was = RpcSender;
            RpcSender = sender;
            try
            {
                var values = new object?[args.Length];
                for (int i = 0; i < args.Length; i++) values[i] = NetworkValues.As(args[i], rpc.Parameters[i].ParameterType);
                rpc.Method.Invoke(component, values);
            }
            catch (TargetInvocationException exception)
            {
                Exception inner = exception.InnerException ?? exception;
                Log.Error($"{component.GetType().Name}.{rpc.Method.Name} on {component.GameObject.Name} failed: {inner.Message}", inner);
            }
            catch (ArgumentException exception)
            {
                Log.Warning($"{component.GetType().Name}.{rpc.Method.Name} on {component.GameObject.Name} couldn't take what was sent: {exception.Message}");
            }
            finally
            {
                RpcSender = was;
            }
        }

        // ---------------------------------------------------------------- Synced variables

        /// <summary>How many times a second synced variables are checked for changes and sent.</summary>
        public static float SyncRate { get; set; } = 20f;

        /// <summary>How long a word about an object this machine hasn't made yet is kept for it (seconds).</summary>
        private const double KeepUnplaced = 5.0;

        private static double _lastSync = double.NegativeInfinity;
        private static readonly List<(PeerId From, byte[] Data, double Until)> _unplaced = new();

        private static void SendSynced()
        {
            double step = 1.0 / Math.Clamp(SyncRate, 1f, 60f);
            if (Math.Floor(Now / step) == Math.Floor(_lastSync / step)) return;
            _lastSync = Now;

            // Words that came before their objects, now there may be one to take them.
            for (int i = 0; i < _unplaced.Count; i++)
            {
                (PeerId from, byte[] data, double until) = _unplaced[i];
                if (Now <= until && !ReceiveSync(from, data, false)) continue;
                _unplaced.RemoveAt(i--);
            }

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8);
            writer.Write(SyncMessage);
            writer.Write((ushort)0);
            int objects = 0;
            // A copy: a Changed method run for a guess taken back may make or destroy things.
            foreach (NetworkObject networked in _objects.Values.ToList())
            {
                if (networked.Synced is not { } parts || networked.GameObject.IsDestroyed || networked.Despawned) continue;
                if (!networked.IsMine)
                {
                    TakeBackGuesses(networked, parts);
                    continue;
                }

                if (WriteSynced(writer, networked, parts, changedOnly: true)) objects++;
                if (objects == ushort.MaxValue) break;
            }

            if (objects == 0) return;
            writer.Flush();
            byte[] message = stream.ToArray();
            BitConverter.TryWriteBytes(message.AsSpan(1), (ushort)objects);
            Network.Broadcast(message, SendMode.Reliable);
        }

        /// <summary>Sends <paramref name="peer"/> every synced variable of everything this machine's in charge of (they've just come).</summary>
        private static void SendAllSynced(PeerId peer)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8);
            writer.Write(SyncMessage);
            writer.Write((ushort)0);
            int objects = 0;
            foreach (NetworkObject networked in _objects.Values)
            {
                if (networked.Synced is not { } parts || networked.GameObject.IsDestroyed || networked.Despawned || !networked.IsMine) continue;
                if (WriteSynced(writer, networked, parts, changedOnly: false)) objects++;
                if (objects == ushort.MaxValue) break;
            }

            if (objects == 0) return;
            writer.Flush();
            byte[] message = stream.ToArray();
            BitConverter.TryWriteBytes(message.AsSpan(1), (ushort)objects);
            Network.Send(peer, message, SendMode.Reliable);
        }

        /// <summary>Writes <paramref name="networked"/>'s synced variables (those changed since last sent, or all), if any.</summary>
        private static bool WriteSynced(BinaryWriter writer, NetworkObject networked, List<SyncedPart> parts, bool changedOnly)
        {
            long start = writer.BaseStream.Position;
            writer.Write(networked.NetworkId);
            long countAt = writer.BaseStream.Position;
            writer.Write((byte)0);
            int count = 0;
            foreach (SyncedPart part in parts)
            {
                for (int i = 0; i < part.Members.Length && count < 255; i++)
                {
                    object? value = part.Members[i].Get(part.Component);
                    if (changedOnly && part.Known[i] && Equals(value, part.Said[i])) continue;
                    if (changedOnly)
                    {
                        part.Said[i] = value;
                        part.Known[i] = true;
                    }

                    writer.Write(part.TypeKey);
                    writer.Write(part.Nth);
                    writer.Write((byte)i);
                    NetworkValues.Write(writer, value);
                    count++;
                }
            }

            if (count == 0)
            {
                writer.BaseStream.SetLength(start);
                writer.BaseStream.Position = start;
                return false;
            }

            long end = writer.BaseStream.Position;
            writer.BaseStream.Position = countAt;
            writer.Write((byte)count);
            writer.BaseStream.Position = end;
            return true;
        }

        /// <summary>
        /// Another machine's object: a synced variable this machine changed is a guess, given a round trip and a little more
        /// for the owner's word to back it up, after which it goes back to what the owner last said.
        /// </summary>
        private static void TakeBackGuesses(NetworkObject networked, List<SyncedPart> parts)
        {
            double wait = (RoundTrip(networked.OwnerPeer) ?? 0.5) + 0.25;
            foreach (SyncedPart part in parts)
            {
                for (int i = 0; i < part.Members.Length; i++)
                {
                    if (!part.Known[i]) continue;
                    SyncedMember member = part.Members[i];
                    object? shown = member.Get(part.Component);
                    if (Equals(shown, part.Said[i]))
                    {
                        part.GuessedAt[i] = double.NaN;
                    }
                    else if (double.IsNaN(part.GuessedAt[i]))
                    {
                        part.GuessedAt[i] = Now;
                    }
                    else if (Now - part.GuessedAt[i] > wait)
                    {
                        part.GuessedAt[i] = double.NaN;
                        member.Set(part.Component, part.Said[i]);
                        part.TellChanged(member, shown);
                    }
                }
            }
        }

        /// <summary>
        /// Takes the owners' word on synced variables. Words about objects this machine hasn't made yet are kept for a few
        /// seconds, in case they're on their way; says whether every object in it was found.
        /// </summary>
        private static bool ReceiveSync(PeerId from, byte[] data, bool keep)
        {
            using var reader = new BinaryReader(new MemoryStream(data, 1, data.Length - 1), Encoding.UTF8);
            int objects = reader.ReadUInt16();
            bool all = true;
            for (int o = 0; o < objects; o++)
            {
                long start = reader.BaseStream.Position;
                uint id = reader.ReadUInt32();
                int count = reader.ReadByte();
                var changes = new (uint Type, byte Nth, byte Member, object? Value)[count];
                for (int i = 0; i < count; i++) changes[i] = (reader.ReadUInt32(), reader.ReadByte(), reader.ReadByte(), NetworkValues.Read(reader));

                NetworkObject? networked = Find(id);
                if (networked == null || !networked.Joined)
                {
                    all = false;
                    if (keep)
                    {
                        // Just this object's part, as a message of its own.
                        long end = reader.BaseStream.Position;
                        var alone = new byte[3 + (end - start)];
                        alone[0] = SyncMessage;
                        alone[1] = 1;
                        Array.Copy(data, 1 + start, alone, 3, end - start);
                        _unplaced.Add((from, alone, Now + KeepUnplaced));
                    }

                    continue;
                }

                if (networked.IsMine || networked.OwnerPeer != from || networked.Synced is not { } parts) continue;
                foreach ((uint type, byte nth, byte index, object? value) in changes)
                {
                    if (parts.FirstOrDefault(p => p.TypeKey == type && p.Nth == nth) is not { } part || index >= part.Members.Length) continue;
                    SyncedMember member = part.Members[index];
                    object? before = member.Get(part.Component);
                    object? taken;
                    try
                    {
                        taken = NetworkValues.As(value, member.Type);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }

                    part.Said[index] = taken;
                    part.Known[index] = true;
                    part.GuessedAt[index] = double.NaN;
                    member.Set(part.Component, taken);
                    if (!Equals(before, taken)) part.TellChanged(member, before);
                }
            }

            return all;
        }
    }
}
