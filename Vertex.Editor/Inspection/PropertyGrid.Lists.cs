using System.Collections;
using System.Runtime.CompilerServices;

using Vertex.Editor.Gui;
using Vertex.Serialization;

namespace Vertex.Editor.Inspection
{
    public sealed partial class PropertyGrid
    {
        /// <summary>
        /// One place in a list or array, for the inspector to read and set as if it were a value of its own: setting it
        /// changes that place in the list, and undo puts back what was there.
        /// </summary>
        internal sealed class ListSlot(IList list, int index)
        {
            public object? Value
            {
                get => index < list.Count ? list[index] : null;
                set
                {
                    if (index < list.Count) list[index] = value;
                }
            }

            public static readonly System.Reflection.PropertyInfo Property = typeof(ListSlot).GetProperty(nameof(Value))!;
        }

        // The slots handed out for each list, kept so a drag on one place merges into one undo.
        private readonly ConditionalWeakTable<IList, List<ListSlot>> _slots = new();

        private ListSlot SlotOf(IList list, int index)
        {
            List<ListSlot> slots = _slots.GetValue(list, _ => new List<ListSlot>());
            while (slots.Count <= index) slots.Add(new ListSlot(list, slots.Count));
            return slots[index];
        }

        /// <summary>
        /// A list or array: its name with how many it holds (type a number to make it that many) and a button to add one,
        /// then a row for each, with a button to take it away. New places start as a copy of the last.
        /// </summary>
        private float ListMember(int id, object owner, InspectedMember member, object? value, float x, float y, float width, int depth)
        {
            Type itemType = SceneFile.ItemType(member.Type)!;
            var list = value as IList;
            int count = list?.Count ?? 0;

            float labelWidth = LabelWidth(width);
            bool open = !_closed.Contains(id);
            bool nowOpen = Widgets.Foldout(id, new Rect(x - 4f, y, labelWidth - 2f, Theme.RowHeight), member.Name, open, bold: false);
            if (nowOpen != open)
            {
                if (nowOpen) _closed.Remove(id);
                else _closed.Add(id);
            }

            if (member.CanWrite)
            {
                var row = new Rect(x + labelWidth, y, width - labelWidth, Theme.RowHeight);
                int size = count;
                if (NumberField.Int(Ui.Id(id, "count"), row.CutRight(28f, 4f).TakeLeft(72f), ref size)) Resize(owner, member, list, itemType, Math.Clamp(size, 0, 10000));
                if (Widgets.IconButton(Ui.Id(id, "add"), row.TakeRight(24f), Icons.Plus, "Add one")) Resize(owner, member, list, itemType, count + 1);
            }
            else
            {
                Ui.Text(new Rect(x + labelWidth + 8f, y, width - labelWidth, Theme.RowHeight), $"{count}", Theme.TextFaint);
            }

            y += Theme.RowHeight + RowGap;

            // Slides open and shut, as settings under a heading do.
            float openness = Ui.Smooth(Ui.Id(id, "open"), nowOpen ? 1f : 0f, 16f);
            if (openness < 0.001f || list == null) return y;

            int heightKey = Ui.Id(id, "height");
            float shownHeight = Ui.Recall(heightKey) * openness;
            Ui.PushClip(new Rect(x - 4f, y, width + 8f, shownHeight));
            float start = y, end = y;
            float inner = width - 14f;

            int remove = -1;
            for (int i = 0; i < count; i++)
            {
                int itemId = Ui.Id(id, i);
                var item = new InspectedMember
                {
                    Member = ListSlot.Property,
                    Name = $"Element {i}",
                    Type = itemType,
                    Kind = InspectedMember.KindOf(itemType)!.Value,
                    CanWrite = member.CanWrite,
                    Range = member.Range
                };

                ListSlot slot = SlotOf(list, i);
                if (member.CanWrite && Widgets.IconButton(Ui.Id(itemId, "remove"), new Rect(x + width - 24f, end, 24f, Theme.RowHeight), Icons.Close, "Take this one away"))
                {
                    remove = i;
                }

                if (item.Kind == MemberKind.Nested)
                {
                    end = Nested(itemId, slot, item, slot.Value, x + 14f, end, inner - 28f, depth + 1, null);
                    continue;
                }

                Row(itemId, x + 14f, end, inner - 28f, item, out Rect field);
                DrawValue(itemId, slot, item, slot.Value, field, null, 0);
                end += Theme.RowHeight + RowGap;
            }

            Ui.Rect(new Rect(x + 4f, start, 1f, MathF.Max(end - start - RowGap, 0f)), Theme.Border);
            Ui.PopClip();
            Ui.Remember(heightKey, end - start);

            if (remove >= 0) Resize(owner, member, list, itemType, count, without: remove);
            return y + shownHeight;
        }

        /// <summary>
        /// Sets the list to a new one <paramref name="size"/> long (less the place <paramref name="without"/>, if given),
        /// keeping what was in it; new places copy the last (a new one of its own, for settings objects).
        /// </summary>
        private void Resize(object owner, InspectedMember member, IList? list, Type itemType, int size, int without = -1)
        {
            var items = new List<object?>();
            for (int i = 0; i < (list?.Count ?? 0); i++)
            {
                if (i != without) items.Add(list![i]);
            }

            if (without >= 0) size = items.Count;
            if (items.Count > size) items.RemoveRange(size, items.Count - size);
            while (items.Count < size) items.Add(NewItem(itemType, items.Count > 0 ? items[^1] : null));

            IList made;
            if (member.Type.IsArray)
            {
                made = Array.CreateInstance(itemType, items.Count);
                for (int i = 0; i < items.Count; i++) made[i] = items[i];
            }
            else
            {
                made = (IList)Activator.CreateInstance(member.Type)!;
                foreach (object? item in items) made.Add(item);
            }

            Set(owner, member, made);
            _history.EndMerge();
        }

        private static object? NewItem(Type type, object? last)
        {
            if (InspectedMember.KindOf(type) == MemberKind.Nested) return Activator.CreateInstance(type);
            if (last != null) return last;
            if (type == typeof(string)) return "";
            if (type == typeof(Color)) return Color.White;
            if (type == typeof(System.Numerics.Quaternion)) return System.Numerics.Quaternion.Identity;
            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }
}
