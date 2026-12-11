using System.Numerics;

namespace Vertex.Networking
{
    /// <summary>
    /// Writes and reads the values RPCs carry and synced variables hold: numbers, true/false, text, vectors, rotations,
    /// colours, bytes, players and network objects (and components on them). Each is a type byte then the value.
    /// </summary>
    internal static class NetworkValues
    {
        private enum Kind : byte
        {
            Null, Float, Bool, Text, Vector3, Color, Object, Int, Double, Vector2, Quaternion, Long, Bytes, Peer, UInt, Vector4, Part
        }

        /// <summary>Whether values of <paramref name="type"/> can go over the network.</summary>
        public static bool CanSend(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type.IsEnum || type == typeof(float) || type == typeof(bool) || type == typeof(string) || type == typeof(Vector3)
                || type == typeof(Color) || type == typeof(int) || type == typeof(double) || type == typeof(Vector2)
                || type == typeof(Quaternion) || type == typeof(long) || type == typeof(byte[]) || type == typeof(PeerId)
                || type == typeof(uint) || type == typeof(Vector4) || typeof(GameObject).IsAssignableFrom(type)
                || typeof(Component).IsAssignableFrom(type);
        }

        public static void Write(BinaryWriter writer, object? value)
        {
            switch (value)
            {
                case null: writer.Write((byte)Kind.Null); break;
                case float f: writer.Write((byte)Kind.Float); writer.Write(f); break;
                case bool b: writer.Write((byte)Kind.Bool); writer.Write(b); break;
                case string s: writer.Write((byte)Kind.Text); writer.Write(s); break;
                case Vector3 v: writer.Write((byte)Kind.Vector3); writer.Write(v.X); writer.Write(v.Y); writer.Write(v.Z); break;
                case Color c: writer.Write((byte)Kind.Color); writer.Write(c.R); writer.Write(c.G); writer.Write(c.B); writer.Write(c.A); break;
                case GameObject gameObject: writer.Write((byte)Kind.Object); writer.Write(IdOf(gameObject)); break;
                case Component component: WritePart(writer, component); break;
                case Enum e: writer.Write((byte)Kind.Long); writer.Write(Convert.ToInt64(e)); break;
                case int i: writer.Write((byte)Kind.Int); writer.Write(i); break;
                case double d: writer.Write((byte)Kind.Double); writer.Write(d); break;
                case Vector2 v: writer.Write((byte)Kind.Vector2); writer.Write(v.X); writer.Write(v.Y); break;
                case Quaternion q: writer.Write((byte)Kind.Quaternion); writer.Write(q.X); writer.Write(q.Y); writer.Write(q.Z); writer.Write(q.W); break;
                case long l: writer.Write((byte)Kind.Long); writer.Write(l); break;
                case byte[] bytes: writer.Write((byte)Kind.Bytes); writer.Write(bytes.Length); writer.Write(bytes); break;
                case PeerId peer: writer.Write((byte)Kind.Peer); writer.Write(peer.Value); break;
                case uint u: writer.Write((byte)Kind.UInt); writer.Write(u); break;
                case Vector4 v: writer.Write((byte)Kind.Vector4); writer.Write(v.X); writer.Write(v.Y); writer.Write(v.Z); writer.Write(v.W); break;
                default: throw new ArgumentException($"A {value.GetType().Name} can't be sent over the network");
            }
        }

        // An object goes as the number everyone knows it by: the network object it's on or under.
        // A component goes as the network object it's on or under, and which of its kind it is there.
        private static void WritePart(BinaryWriter writer, Component component)
        {
            if (NetworkObject.Above(component) is not { NetworkId: not 0 } networked)
            {
                writer.Write((byte)Kind.Null);
                return;
            }

            (uint type, byte nth) = networked.KeyOf(component);
            writer.Write((byte)Kind.Part);
            writer.Write(networked.NetworkId);
            writer.Write(type);
            writer.Write(nth);
        }

        private static Component? ReadPart(BinaryReader reader)
        {
            uint id = reader.ReadUInt32();
            uint type = reader.ReadUInt32();
            byte nth = reader.ReadByte();
            return NetworkScene.Find(id)?.PartWithKey(type, nth);
        }

        private static uint IdOf(GameObject gameObject)
        {
            for (Transform? at = gameObject.Transform; at != null; at = at.Parent)
            {
                if (at.GameObject.GetComponent<NetworkObject>() is { NetworkId: not 0 } networked) return networked.NetworkId;
            }

            return 0;
        }

        public static object? Read(BinaryReader reader) => (Kind)reader.ReadByte() switch
        {
            Kind.Null => null,
            Kind.Float => reader.ReadSingle(),
            Kind.Bool => reader.ReadBoolean(),
            Kind.Text => reader.ReadString(),
            Kind.Vector3 => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
            Kind.Color => new Color(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
            Kind.Object => NetworkScene.Find(reader.ReadUInt32())?.GameObject,
            Kind.Int => reader.ReadInt32(),
            Kind.Double => reader.ReadDouble(),
            Kind.Vector2 => new Vector2(reader.ReadSingle(), reader.ReadSingle()),
            Kind.Quaternion => new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
            Kind.Long => reader.ReadInt64(),
            Kind.Bytes => reader.ReadBytes(Math.Max(reader.ReadInt32(), 0)),
            Kind.Peer => new PeerId(reader.ReadUInt64()),
            Kind.UInt => reader.ReadUInt32(),
            Kind.Vector4 => new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
            Kind.Part => ReadPart(reader),
            var kind => throw new IOException($"Unknown value type {(byte)kind}")
        };

        /// <summary>
        /// <paramref name="value"/> as a <paramref name="type"/>, as read for a parameter or variable of it: numbers turned
        /// into the number type wanted, enums from their number, an object into the component wanted on it.
        /// </summary>
        public static object? As(object? value, Type type)
        {
            Type plain = Nullable.GetUnderlyingType(type) ?? type;
            if (value == null) return type.IsValueType && plain == type ? Activator.CreateInstance(type) : null;
            if (plain.IsInstanceOfType(value)) return value;
            if (plain.IsEnum) return Enum.ToObject(plain, Convert.ToInt64(value));
            if (typeof(Component).IsAssignableFrom(plain) && value is GameObject gameObject) return gameObject.Components.FirstOrDefault(plain.IsInstanceOfType);
            if (plain == typeof(GameObject) && value is Component component) return component.GameObject;
            if (typeof(Component).IsAssignableFrom(plain) && value is Component other) return other.GameObject.Components.FirstOrDefault(plain.IsInstanceOfType);
            if (value is IConvertible && plain.IsPrimitive) return Convert.ChangeType(value, plain);
            throw new ArgumentException($"A {value.GetType().Name} arrived where a {plain.Name} was wanted");
        }
    }
}
