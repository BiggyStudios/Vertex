using System.Numerics;
using System.Runtime.CompilerServices;

using Vertex.Editor.Gui;
using Vertex.Editor.Inspection;
using Vertex.Input;
using Vertex.UI;

namespace Vertex.Editor.Tests
{
    /// <summary>Lists and arrays in the inspector: how many, each one's value, adding and taking away.</summary>
    public class ListEditingTests : EditorTest
    {
        public sealed class Wave
        {
            public int Count = 3;
        }

        public sealed class Patrol
        {
            public List<float> Speeds = [1f, 2f];
            public Vector3[] Points = [];
            public List<Wave> Waves = [];
        }

        private static void UiFrame(Action draw)
        {
            Time.Advance(1.0 / 60.0);
            Canvas.BeginFrame(ScreenWidth, ScreenHeight, ScreenHeight);
            Ui.BeginFrame(1f / 60f);
            draw();
            Ui.EndFrame();
            Canvas.EndFrame();
            InputSystem.EndFrame();
        }

        [Fact]
        public void Lists_and_arrays_of_what_the_inspector_edits_are_shown_as_lists()
        {
            IReadOnlyList<InspectedMember> members = InspectedMember.Of(typeof(Patrol));
            Assert.All(members, member => Assert.Equal(MemberKind.List, member.Kind));
            Assert.Equal(["Speeds", "Points", "Waves"], members.Select(m => m.Name));
        }

        [Fact]
        public void A_place_is_typed_into_and_one_added_as_a_copy_of_the_last_each_one_undo()
        {
            var context = new EditorContext();
            var patrol = new Patrol();
            var grid = new PropertyGrid(context);
            void Draw() => grid.Draw(patrol, 0f, 0f, 400f);

            int list = Ui.Id(RuntimeHelpers.GetHashCode(patrol), "Speeds");
            int second = Ui.Id(list, 1);
            UiFrame(Draw);
            NumberField.BeginTyping(second);
            UiFrame(Draw);
            foreach (char c in "7") InputSystem.TypeCharacter(c);
            UiFrame(Draw);
            InputSystem.PressKey(Key.Enter);
            UiFrame(Draw);

            Assert.Equal([1f, 7f], patrol.Speeds);

            // The + at the end of the list's row.
            InputSystem.MoveMouse(new Vector2(388f, Theme.RowHeight / 2f));
            UiFrame(Draw);
            InputSystem.PressButton(MouseButton.Left);
            UiFrame(Draw);
            InputSystem.ReleaseButton(MouseButton.Left);
            UiFrame(Draw);

            Assert.Equal([1f, 7f, 7f], patrol.Speeds);

            context.History.Undo();
            Assert.Equal([1f, 7f], patrol.Speeds);
            context.History.Undo();
            Assert.Equal([1f, 2f], patrol.Speeds);
        }
    }
}
