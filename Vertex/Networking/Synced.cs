using System.Reflection;

namespace Vertex.Networking
{
    /// <summary>
    /// Marks a method of a component on a <see cref="NetworkObject"/> as one other machines can call, with
    /// <see cref="Component.Rpc"/>: <c>Rpc(nameof(Explode), NetworkTarget.Everyone, where, 4f)</c> runs <c>Explode(where, 4f)</c> on
    /// the same component on every machine. Its parameters can be numbers, true/false, text, vectors, rotations, colours,
    /// enums, bytes, players (<see cref="PeerId"/>), and network objects or components on them. Only methods marked with
    /// this can be called from another machine. Inside it, <see cref="NetworkScene.RpcSender"/> says who called it.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RpcAttribute : Attribute
    {
        /// <summary>
        /// How the call travels: <see cref="SendMode.Reliable"/> (the default) always arrives, in order;
        /// <see cref="SendMode.Unreliable"/> is quicker but may be lost, for calls made many times a second.
        /// </summary>
        public SendMode Mode { get; set; } = SendMode.Reliable;
    }

    /// <summary>
    /// Marks a property or field of a component on a <see cref="NetworkObject"/> as the same on every machine: its owner
    /// sets it, and every other machine's copy follows (sent when it changes, up to <see cref="NetworkScene.SyncRate"/>
    /// times a second, and to anyone who joins). It can hold the same kinds of value an <see cref="RpcAttribute"/> method
    /// takes.
    /// <para>
    /// Another machine can set it too, as a guess (it shot an enemy: its health is surely lower now). The guess shows at
    /// once, and the owner's next word replaces it; if none comes within a round trip and a little more, it goes back to
    /// what the owner last said.
    /// </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public sealed class SyncedAttribute : Attribute
    {
        /// <summary>
        /// A method of the component to call on other machines when the owner's word changes what they show: with no
        /// parameters, or one for the value it had before.
        /// </summary>
        public string? Changed { get; set; }
    }

    /// <summary>A synced variable of a component type: how to read and write it, and what to call when it changes.</summary>
    internal sealed class SyncedMember
    {
        public required string Name { get; init; }
        public required Type Type { get; init; }
        public required Func<object, object?> Get { get; init; }
        public required Action<object, object?> Set { get; init; }
        public MethodInfo? Changed { get; init; }

        private static readonly Dictionary<Type, SyncedMember[]> _ofType = new();

        /// <summary><paramref name="type"/>'s synced variables, by name, so they're numbered the same on every machine.</summary>
        public static SyncedMember[] Of(Type type)
        {
            if (_ofType.TryGetValue(type, out SyncedMember[]? known)) return known;

            var found = new List<SyncedMember>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            for (Type? at = type; at != null && at != typeof(Component); at = at.BaseType)
            {
                foreach (MemberInfo member in at.GetMembers(flags | BindingFlags.DeclaredOnly))
                {
                    if (member.GetCustomAttribute<SyncedAttribute>() is not { } synced) continue;
                    Type valueType = member switch
                    {
                        PropertyInfo property => property.PropertyType,
                        FieldInfo field => field.FieldType,
                        _ => typeof(void)
                    };

                    if (!NetworkValues.CanSend(valueType))
                    {
                        throw new InvalidOperationException($"{type.Name}.{member.Name} is synced, but a {valueType.Name} can't go over the network");
                    }

                    MethodInfo? changed = synced.Changed == null ? null : type.GetMethod(synced.Changed, flags);
                    if (synced.Changed != null && (changed == null || changed.GetParameters().Length > 1))
                    {
                        throw new InvalidOperationException($"{type.Name}.{member.Name} calls {synced.Changed} when it changes, but there's no such method with no parameters or one");
                    }

                    found.Add(member switch
                    {
                        PropertyInfo property => new SyncedMember
                        {
                            Name = property.Name, Type = valueType, Changed = changed,
                            Get = property.GetValue, Set = property.SetValue
                        },
                        FieldInfo field => new SyncedMember
                        {
                            Name = field.Name, Type = valueType, Changed = changed,
                            Get = field.GetValue, Set = field.SetValue
                        },
                        _ => throw new InvalidOperationException()
                    });
                }
            }

            return _ofType[type] = found.OrderBy(m => m.Name, StringComparer.Ordinal).ToArray();
        }
    }

    /// <summary>One component's synced variables on one network object, and what's known about each.</summary>
    internal sealed class SyncedPart
    {
        public required Component Component { get; init; }
        public required uint TypeKey { get; init; }
        public required byte Nth { get; init; }
        public required SyncedMember[] Members { get; init; }

        // The owner: what was last sent. Others: what the owner last said.
        public required object?[] Said { get; init; }
        public required bool[] Known { get; init; }

        // Others: when this machine's own guess at each began (NaN while it shows the owner's word).
        public required double[] GuessedAt { get; init; }

        /// <summary>The synced parts of <paramref name="networked"/>, or null if it has none.</summary>
        public static List<SyncedPart>? Of(NetworkObject networked)
        {
            List<SyncedPart>? parts = null;
            var seen = new Dictionary<Type, int>();
            foreach (Component component in networked.Parts())
            {
                Type type = component.GetType();
                int nth = seen.GetValueOrDefault(type);
                seen[type] = nth + 1;
                SyncedMember[] members = SyncedMember.Of(type);
                if (members.Length == 0) continue;

                parts ??= new List<SyncedPart>();
                parts.Add(new SyncedPart
                {
                    Component = component, TypeKey = NetworkObject.TypeKey(type), Nth = (byte)Math.Min(nth, 255), Members = members,
                    Said = new object?[members.Length], Known = new bool[members.Length],
                    GuessedAt = Enumerable.Repeat(double.NaN, members.Length).ToArray()
                });
            }

            return parts;
        }

        /// <summary>Calls <paramref name="member"/>'s Changed method, if it has one, with the value it had before.</summary>
        public void TellChanged(SyncedMember member, object? before)
        {
            if (member.Changed == null) return;
            try
            {
                member.Changed.Invoke(Component, member.Changed.GetParameters().Length == 0 ? [] : [NetworkValues.As(before, member.Changed.GetParameters()[0].ParameterType)]);
            }
            catch (TargetInvocationException exception)
            {
                Log.Error($"{Component.GetType().Name}.{member.Changed.Name} failed after {member.Name} changed: {exception.InnerException?.Message}", exception.InnerException ?? exception);
            }
        }
    }
}
