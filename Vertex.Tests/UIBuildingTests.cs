using System.Numerics;

using Vertex.Input;
using Vertex.Rendering;
using Vertex.UI;

namespace Vertex.Tests
{
    /// <summary>
    /// The pieces for building a game's whole UI from objects: fitting to content, fading and scaling groups, places to
    /// click with hover transitions, lists from a template, markers over the world, scrolling, shapes and shading.
    /// </summary>
    public class UIBuildingTests : EngineTest
    {
        private readonly GameObject _canvas;

        public UIBuildingTests()
        {
            _canvas = new GameObject("Canvas");
            _canvas.AddComponent<UICanvas>();
        }

        public override void Dispose()
        {
            UISystem.Reset();
            base.Dispose();
        }

        private GameObject Piece(string name, Vector2 size, GameObject? parent = null)
        {
            var piece = new GameObject(name);
            piece.Transform.Parent = (parent ?? _canvas).Transform;
            piece.AddComponent<UIRect>().Size = size;
            return piece;
        }

        private static GameLoop Start()
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 1);
            return loop;
        }

        private static void Press(GameLoop loop, Action press, Action release)
        {
            RunFrames(loop, 1);
            InputSystem.EndFrame();
            press();
            RunFrames(loop, 1);
            InputSystem.EndFrame();
            release();
            RunFrames(loop, 1);
            InputSystem.EndFrame();
        }

        private static void Click(GameLoop loop, Vector2 at)
        {
            InputSystem.MoveMouse(at);
            Press(loop, () => InputSystem.PressButton(MouseButton.Left), () => InputSystem.ReleaseButton(MouseButton.Left));
        }

        [Fact]
        public void A_pill_fits_its_row_of_words_with_its_padding_and_grows_with_them()
        {
            // A pill in the middle of the screen: two fitted words in a row, 10 apart, 18 in from each side.
            GameObject pill = Piece("Pill", new Vector2(10f, 38f));
            var row = pill.AddComponent<UIHorizontalLayout>();
            row.Spacing = 10f;
            row.StretchHeight = false;
            row.VerticalAlign = TextVerticalAlign.Middle;
            row.PaddingSides = new Vector4(18f, 0f, 18f, 0f);
            pill.AddComponent<UIContentFit>().FitHeight = false;

            UIText Word(string text)
            {
                GameObject word = Piece(text, Vector2.One, pill);
                UIText label = word.AddComponent<UIText>();
                label.Text = text;
                label.FontSize = 23f;
                word.AddComponent<UIContentFit>();
                return label;
            }

            UIText phase = Word("ROUND 2/5");
            UIText detail = Word("14 LEFT");
            GameLoop loop = Start();

            Vector2 phaseSize = Canvas.MeasureText(Font.Default, "ROUND 2/5", 23f);
            Vector2 detailSize = Canvas.MeasureText(Font.Default, "14 LEFT", 23f);
            UIRect pillRect = pill.GetComponent<UIRect>()!;
            Assert.Equal(phaseSize.X + 10f + detailSize.X + 36f, pillRect.ScreenSize.X, 0.01f);
            Assert.Equal(phaseSize, phase.GetComponent<UIRect>()!.ScreenSize);

            // The pivot's in the middle, so it grows both ways, staying centred.
            Assert.Equal(640f, pillRect.ScreenPosition.X + pillRect.ScreenSize.X * 0.5f, 0.01f);
            Assert.Equal(pillRect.ScreenPosition.X + 18f, phase.GetComponent<UIRect>()!.ScreenPosition.X, 0.01f);

            detail.Text = "114 LEFT";
            RunFrames(loop, 1);
            Assert.Equal(phaseSize.X + 10f + Canvas.MeasureText(Font.Default, "114 LEFT", 23f).X + 36f, pillRect.ScreenSize.X, 0.01f);
        }

        [Fact]
        public void A_group_fades_everything_under_it_and_can_stop_it_taking_the_mouse()
        {
            GameObject menu = Piece("Menu", new Vector2(300f, 300f));
            UIGroup group = menu.AddComponent<UIGroup>();
            GameObject piece = Piece("Play", new Vector2(200f, 60f), menu);
            UIButton button = piece.AddComponent<UIButton>();
            int clicks = 0;
            button.Clicked += () => clicks++;

            group.Interactable = false;
            GameLoop loop = Start();
            Click(loop, new Vector2(640f, 360f));
            Assert.Equal(0, clicks);

            group.Interactable = true;
            Click(loop, new Vector2(640f, 360f));
            Assert.Equal(1, clicks);

            // Faded to half, a panel in it is drawn at half its own colour.
            Piece("Backing", new Vector2(10f, 10f), menu).AddComponent<UIPanel>().Color = new Color(0.2f, 0.2f, 0.2f, 0.8f);
            group.Alpha = 0.5f;
            RunFrames(loop, 1);
            Assert.Contains(Canvas.ReadyQuads, quad => MathF.Abs(quad.TopLeft.Color.W - 0.4f) < 0.001f);

            // Faded right out, it isn't drawn or clicked at all.
            group.Alpha = 0f;
            Click(loop, new Vector2(640f, 360f));
            Assert.Equal(1, clicks);
        }

        [Fact]
        public void A_piece_scaled_up_is_drawn_and_clicked_bigger_about_its_pivot()
        {
            // 100 square in the middle, doubled: it reaches 100 out from the middle, not 50.
            GameObject piece = Piece("Big", new Vector2(100f, 100f));
            piece.GetComponent<UIRect>()!.Scale = 2f;
            UIClickable clickable = piece.AddComponent<UIClickable>();
            int clicks = 0;
            clickable.Clicked += () => clicks++;

            GameLoop loop = Start();
            Click(loop, new Vector2(640f + 80f, 360f));
            Assert.Equal(1, clicks);
            Click(loop, new Vector2(640f + 110f, 360f));
            Assert.Equal(1, clicks);
        }

        [Fact]
        public void A_clickable_takes_left_and_right_clicks_and_keys_standing_in_for_them()
        {
            GameObject card = Piece("Card", new Vector2(200f, 100f));
            UIClickable clickable = card.AddComponent<UIClickable>();
            int left = 0, right = 0;
            clickable.Clicked += () => left++;
            clickable.RightClicked += () => right++;
            UISystem.ClickKeys.Add(Key.GamepadSouth);

            GameLoop loop = Start();
            Click(loop, new Vector2(640f, 360f));
            InputSystem.MoveMouse(new Vector2(650f, 370f));
            Press(loop, () => InputSystem.PressButton(MouseButton.Right), () => InputSystem.ReleaseButton(MouseButton.Right));
            Press(loop, () => InputSystem.PressKey(Key.GamepadSouth), () => InputSystem.ReleaseKey(Key.GamepadSouth));

            Assert.Equal(2, left);
            Assert.Equal(1, right);
            Assert.True(clickable.Hovered);
            Assert.True(clickable.Hover > 0f);
        }

        [Fact]
        public void A_transition_moves_and_grows_a_piece_as_the_mouse_comes_over_its_clickable()
        {
            // A button-sized clickable, its label 20 in from the left, sliding 8 further in with the mouse over it.
            GameObject button = Piece("Button", new Vector2(300f, 46f));
            UIClickable clickable = button.AddComponent<UIClickable>();
            clickable.HoverSpeed = 60f;
            GameObject label = Piece("Label", new Vector2(100f, 30f), button);
            UIRect labelRect = label.GetComponent<UIRect>()!;
            labelRect.AnchorMin = labelRect.AnchorMax = Vector2.Zero;
            labelRect.Pivot = Vector2.Zero;
            labelRect.Position = new Vector2(20f, 8f);
            UITransition transition = label.AddComponent<UITransition>();
            transition.HoverOffset = new Vector2(8f, 0f);
            transition.HoverGrow = new Vector2(2f, 8f);

            GameLoop loop = Start();
            UIRect buttonRect = button.GetComponent<UIRect>()!;
            Assert.Equal(buttonRect.ScreenPosition.X + 20f, labelRect.ScreenPosition.X, 0.01f);

            InputSystem.MoveMouse(new Vector2(640f, 360f));
            RunFrames(loop, 10);
            Assert.Equal(1f, clickable.Hover, 0.01f);
            Assert.Equal(buttonRect.ScreenPosition.X + 28f, labelRect.ScreenPosition.X, 0.1f);
            Assert.Equal(new Vector2(102f, 38f), labelRect.ScreenSize);

            // Selected counts as hovered.
            InputSystem.MoveMouse(new Vector2(10f, 10f));
            clickable.Selected = true;
            RunFrames(loop, 10);
            Assert.Equal(buttonRect.ScreenPosition.X + 28f, labelRect.ScreenPosition.X, 0.1f);
        }

        [Fact]
        public void A_click_handler_that_throws_is_logged_and_the_game_carries_on()
        {
            GameObject button = Piece("Button", new Vector2(300f, 46f));
            UIClickable clickable = button.AddComponent<UIClickable>();
            clickable.ClickOnPress = true;
            int clicks = 0;
            clickable.Clicked += () =>
            {
                clicks++;
                if (clicks == 1) throw new InvalidOperationException("a bug in the game's handler");
            };

            GameLoop loop = Start();
            var errors = new List<string>();
            void Heard(LogEntry entry)
            {
                if (entry.Level == LogLevel.Error) errors.Add(entry.Message);
            }

            Log.Written += Heard;
            try
            {
                Click(loop, new Vector2(640f, 360f));
                Click(loop, new Vector2(640f, 360f));
            }
            finally
            {
                Log.Written -= Heard;
            }

            Assert.Equal(2, clicks);
            Assert.Contains(errors, e => e.Contains("a bug in the game's handler"));
        }

        [Fact]
        public void A_clickable_that_only_shows_while_the_mouse_is_over_it_can_still_be_pointed_at_and_clicked()
        {
            // A row that's see-through till the mouse comes over it (its own transition fades it to nothing).
            GameObject row = Piece("Row", new Vector2(300f, 30f));
            row.AddComponent<UIPanel>().Color = new Color(1f, 1f, 1f, 0.2f);
            UIClickable clickable = row.AddComponent<UIClickable>();
            clickable.ClickOnPress = true;
            row.AddComponent<UITransition>().IdleAlpha = 0f;
            int clicks = 0;
            clickable.Clicked += () => clicks++;

            GameLoop loop = Start();
            InputSystem.MoveMouse(new Vector2(640f, 360f));
            RunFrames(loop, 10);
            Assert.True(clickable.Hovered);
            Assert.True(clickable.Hover > 0.5f);
            Click(loop, new Vector2(640f, 360f));
            Assert.Equal(1, clicks);
        }

        [Fact]
        public void A_list_copies_its_template_for_each_item_and_keeps_the_copies_for_next_time()
        {
            GameObject column = Piece("Rows", new Vector2(200f, 400f));
            column.AddComponent<UIVerticalLayout>().Spacing = 4f;
            UIList list = column.AddComponent<UIList>();
            GameObject template = Piece("Row", new Vector2(200f, 30f), column);
            template.AddComponent<UIText>().Text = "?";

            GameLoop loop = Start();
            IReadOnlyList<GameObject> rows = list.SetCount(3);
            for (int i = 0; i < rows.Count; i++) rows[i].GetComponent<UIText>()!.Text = $"Row {i}";
            RunFrames(loop, 1);

            Assert.False(template.Active);
            Assert.Equal(3, rows.Count);
            Assert.Equal("Row 2", list[2].GetComponent<UIText>()!.Text);
            Assert.Equal(list[0].GetComponent<UIRect>()!.ScreenPosition.Y + 34f, list[1].GetComponent<UIRect>()!.ScreenPosition.Y, 0.01f);

            GameObject first = list[0];
            list.SetCount(1);
            Assert.False(list[1].Active);
            list.SetCount(2);
            Assert.Same(first, list[0]);
            Assert.True(list[1].Active);
            Assert.Equal(2, column.Transform.Children.Count(c => c.GameObject.Active));
        }

        [Fact]
        public void A_marker_sits_over_its_point_in_the_world_and_at_the_edge_pointing_the_way_when_its_off_the_screen()
        {
            var eye = new GameObject("Eye");
            eye.AddComponent<Camera>();
            GameObject marker = Piece("Marker", new Vector2(20f, 20f));
            UIWorldAnchor anchor = marker.AddComponent<UIWorldAnchor>();
            anchor.WorldPosition = new Vector3(0f, 0f, 10f);
            anchor.KeepOnScreen = true;
            anchor.ScreenMargin = 40f;

            GameLoop loop = Start();
            UIRect rect = marker.GetComponent<UIRect>()!;
            Assert.True(anchor.Showing);
            Assert.False(anchor.AtEdge);
            Assert.Equal(new Vector2(630f, 350f), rect.ScreenPosition, new ToleranceComparer(0.5f));
            Assert.Equal(10f, anchor.Distance, 0.01f);

            // Behind and to the right: at the right-hand edge, pointing right.
            anchor.WorldPosition = new Vector3(10f, 0f, -1f);
            RunFrames(loop, 1);
            Assert.True(anchor.AtEdge);
            Assert.Equal(1f, anchor.EdgeDirection.X, 0.01f);
            Assert.Equal(1280f - 56f, rect.ScreenPosition.X + 10f, 0.5f);

            // Without keeping on the screen, behind it's hidden: not laid out or drawn.
            anchor.KeepOnScreen = false;
            anchor.ScreenMargin = 0f;
            RunFrames(loop, 1);
            Assert.False(anchor.Showing);
            Assert.DoesNotContain(UISystem.Elements, element => element.GameObject == marker);
        }

        [Fact]
        public void A_scroll_view_scrolls_with_the_wheel_and_hides_what_scrolls_out_of_it()
        {
            GameObject window = Piece("Window", new Vector2(200f, 100f));
            UIScrollView view = window.AddComponent<UIScrollView>();
            view.Smooth = false;
            UIRect windowRect = window.GetComponent<UIRect>()!;
            windowRect.AnchorMin = windowRect.AnchorMax = windowRect.Pivot = Vector2.Zero;
            window.AddComponent<UIVerticalLayout>().Spacing = 0f;
            var rows = Enumerable.Range(0, 5).Select(i =>
            {
                GameObject row = Piece($"Row {i}", new Vector2(200f, 50f), window);
                return row.AddComponent<UIClickable>();
            }).ToList();
            int clicked = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                int index = i;
                rows[i].Clicked += () => clicked = index;
            }

            GameLoop loop = Start();
            Assert.Equal(250f, view.ContentHeight, 0.01f);
            Assert.Equal(150f, view.MaxScroll, 0.01f);

            // Row 3 is out of the window, so a click where it would be misses.
            Click(loop, new Vector2(100f, 175f));
            Assert.Equal(-1, clicked);

            InputSystem.MoveMouse(new Vector2(100f, 50f));
            InputSystem.Scroll(-2f);
            RunFrames(loop, 2);
            InputSystem.EndFrame();
            Assert.Equal(120f, view.Scroll, 0.01f);

            // Now row 3 starts 30 down the window.
            Click(loop, new Vector2(100f, 40f));
            Assert.Equal(3, clicked);
        }

        [Fact]
        public void Fading_shading_and_scaling_the_canvas_change_what_it_draws()
        {
            Canvas.BeginFrame(1280, 720);
            Canvas.PushAlpha(0.5f);
            Canvas.PushTint(new Color(1f, 0f, 0f, 1f), 1f);
            Canvas.DrawRect(Vector2.Zero, new Vector2(10f, 10f), Color.White);
            Canvas.PopTint();
            Canvas.PopAlpha();
            Canvas.PushScale(new Vector2(100f, 100f), 2f);
            Canvas.DrawRect(new Vector2(100f, 100f), new Vector2(10f, 10f), Color.White);
            Canvas.PopScale();
            Canvas.DrawRect(Vector2.Zero, new Vector2(10f, 10f), Color.White);
            Canvas.EndFrame();

            IReadOnlyList<Rendering.CanvasQuad> quads = Canvas.ReadyQuads;
            Assert.Equal(new Vector4(0.5f, 0f, 0f, 0.5f), quads[0].TopLeft.Color);
            Assert.Equal(new Vector2(100f, 100f), quads[1].TopLeft.Position);
            Assert.Equal(new Vector2(120f, 120f), quads[1].BottomRight.Position);
            Assert.Equal(new Vector4(1f), quads[2].TopLeft.Color);
        }

        [Fact]
        public void Shapes_panels_with_shadows_and_shading_and_a_bars_rim_draw()
        {
            int Drawn(UIGraphic graphic, Vector2 size)
            {
                Canvas.BeginFrame(1280, 720);
                graphic.Draw(Vector2.Zero, size, hovered: false, pressed: false);
                Canvas.EndFrame();
                return Canvas.ReadyQuads.Count;
            }

            foreach (UIShapeKind kind in Enum.GetValues<UIShapeKind>())
            {
                Assert.True(Drawn(new UIShape { Kind = kind, Rotation = 30f }, new Vector2(40f, 40f)) > 0, $"{kind} drew nothing");
            }

            // Shadow, shaded fill and outline: three.
            var panel = new UIPanel { ShadowColor = new Color(0f, 0f, 0f, 0.3f), Gradient = UIGradient.Down, OutlineColor = Color.White };
            Assert.Equal(3, Drawn(panel, new Vector2(100f, 40f)));

            // Rim, track and fill; nothing filled is no fill.
            var bar = new UIProgressBar { OutlineColor = new Color(0f, 0f, 0f, 0.45f), Padding = 0f, Smooth = false, MinFillLength = 7f, Value = 0.01f };
            Assert.Equal(3, Drawn(bar, new Vector2(200f, 7f)));
            bar.Value = 0f;
            Assert.Equal(2, Drawn(bar, new Vector2(200f, 7f)));
        }

        [Fact]
        public void A_full_width_slider_reaches_its_ends_and_a_switch_flips_when_clicked()
        {
            // 400 wide in the middle: from x = 440 to 840, the knob's middle reaching both ends.
            GameObject piece = Piece("Volume", new Vector2(400f, 22f));
            UISlider slider = piece.AddComponent<UISlider>();
            slider.FullWidthTrack = true;
            slider.TrackHeight = 6f;
            slider.KnobRadius = 7f;
            slider.KnobHoverGrow = 2f;
            GameObject row = Piece("Fullscreen", new Vector2(300f, 26f));
            row.GetComponent<UIRect>()!.Position = new Vector2(0f, 100f);
            UIToggle toggle = row.AddComponent<UIToggle>();
            toggle.Look = ToggleLook.Switch;
            toggle.Label = "";

            GameLoop loop = Start();
            Click(loop, new Vector2(440f + 300f, 360f));
            Assert.Equal(0.75f, slider.Value, 0.01f);
            Click(loop, new Vector2(839.8f, 360f));
            Assert.Equal(1f, slider.Value, 0.01f);

            Click(loop, new Vector2(640f, 460f));
            Assert.True(toggle.IsOn);
            RunFrames(loop, 30);

            // The switch: its pill and knob, the knob over at the right end once it's on.
            Canvas.BeginFrame(1280, 720);
            toggle.Draw(Vector2.Zero, new Vector2(300f, 26f), hovered: false, pressed: false);
            Canvas.EndFrame();
            Assert.Equal(2, Canvas.ReadyQuads.Count);
            Assert.True(Canvas.ReadyQuads[1].TopLeft.Position.X > 270f);
        }

        [Fact]
        public void A_square_slider_switch_and_box_are_drawn_with_no_round_corners()
        {
            float RoundestDrawn(Action draw)
            {
                Canvas.BeginFrame(1280, 720);
                draw();
                Canvas.EndFrame();
                Assert.NotEmpty(Canvas.ReadyQuads);
                // (Lines, such as the tick, and circles keep other numbers in ShapeStyle: rectangles are those with 0 in W.)
                return Canvas.ReadyQuads.Where(quad => quad.ShapeStyle.W == 0f).Max(quad => quad.ShapeStyle.X);
            }

            UISlider slider = Piece("Volume", new Vector2(200f, 22f)).AddComponent<UISlider>();
            slider.Square = true;
            slider.Value = 0.5f;
            slider.KnobShadowColor = new Color(0f, 0f, 0f, 0.4f);
            UIToggle toggle = Piece("Switch", new Vector2(200f, 22f)).AddComponent<UIToggle>();
            toggle.Square = true;
            toggle.Look = ToggleLook.Switch;
            toggle.Label = "";
            toggle.IsOn = true;
            UIToggle box = Piece("Box", new Vector2(200f, 22f)).AddComponent<UIToggle>();
            box.Square = true;
            box.Label = "";
            box.IsOn = true;
            Assert.Equal(0f, RoundestDrawn(() => slider.Draw(Vector2.Zero, new Vector2(200f, 22f), hovered: false, pressed: false)));
            Assert.Equal(0f, RoundestDrawn(() => toggle.Draw(Vector2.Zero, new Vector2(200f, 22f), hovered: false, pressed: false)));
            Assert.Equal(0f, RoundestDrawn(() => box.Draw(Vector2.Zero, new Vector2(200f, 22f), hovered: false, pressed: false)));

            // Not square, as they always were: a round knob and a pill.
            slider.Square = false;
            toggle.Square = false;
            Assert.True(RoundestDrawn(() => slider.Draw(Vector2.Zero, new Vector2(200f, 22f), hovered: false, pressed: false)) > 0f);
            Assert.True(RoundestDrawn(() => toggle.Draw(Vector2.Zero, new Vector2(200f, 22f), hovered: false, pressed: false)) > 0f);
        }

        [Fact]
        public void A_raised_panel_has_a_lit_band_along_its_top_and_a_shaded_one_along_its_bottom_inside_its_outline()
        {
            var light = new Color(1f, 1f, 1f, 0.5f);
            var shade = new Color(0f, 0f, 0f, 0.6f);
            UIPanel panel = Piece("Slab", new Vector2(100f, 40f)).AddComponent<UIPanel>();
            panel.CornerRadius = 0f;
            panel.Color = new Color(0.2f, 0.2f, 0.25f, 1f);
            panel.OutlineColor = Color.Black;
            panel.OutlineWidth = 2f;
            panel.Bevel = 3f;
            panel.BevelLight = light;
            panel.BevelShade = shade;

            List<(Vector2 From, Vector2 To)> Drawn(Color color)
            {
                Canvas.BeginFrame(1280, 720);
                panel.Draw(new Vector2(10f, 20f), new Vector2(100f, 40f), hovered: false, pressed: false);
                Canvas.EndFrame();
                var premultiplied = new Vector4(color.R * color.A, color.G * color.A, color.B * color.A, color.A);
                return Canvas.ReadyQuads.Where(quad => Vector4.Distance(quad.TopLeft.Color, premultiplied) < 0.001f)
                    .Select(quad => (quad.TopLeft.Position / Canvas.Scale, quad.BottomRight.Position / Canvas.Scale)).ToList();
            }

            // Inside the 2 wide outline: from 12 to 108 across, 3 deep at the top (22 to 25) and the bottom (55 to 58).
            var top = Assert.Single(Drawn(light));
            Assert.Equal(new Vector2(12f, 22f), top.From);
            Assert.Equal(new Vector2(108f, 25f), top.To);
            var bottom = Assert.Single(Drawn(shade));
            Assert.Equal(new Vector2(12f, 55f), bottom.From);
            Assert.Equal(new Vector2(108f, 58f), bottom.To);

            panel.Bevel = 0f;
            Assert.Empty(Drawn(light));
            Assert.Empty(Drawn(shade));
        }

        [Fact]
        public void A_switch_and_a_slider_can_be_outlined_round_their_track_and_knob()
        {
            var ink = new Color(0.02f, 0.03f, 0.04f, 1f);
            int Outlines(Action draw)
            {
                Canvas.BeginFrame(1280, 720);
                draw();
                Canvas.EndFrame();
                return Canvas.ReadyQuads.Count(quad => quad.ShapeStyle.Y > 0f && Vector4.Distance(quad.TopLeft.Color, new Vector4(ink.R, ink.G, ink.B, 1f)) < 0.001f);
            }

            UISlider slider = Piece("Volume", new Vector2(200f, 22f)).AddComponent<UISlider>();
            slider.Square = true;
            slider.Value = 0.5f;
            UIToggle toggle = Piece("Switch", new Vector2(200f, 22f)).AddComponent<UIToggle>();
            toggle.Square = true;
            toggle.Look = ToggleLook.Switch;
            toggle.Label = "";
            void DrawSlider() => slider.Draw(Vector2.Zero, new Vector2(200f, 22f), hovered: false, pressed: false);
            void DrawToggle() => toggle.Draw(Vector2.Zero, new Vector2(200f, 22f), hovered: false, pressed: false);

            // None till asked for, as before.
            Assert.Equal(0, Outlines(DrawSlider));
            Assert.Equal(0, Outlines(DrawToggle));

            slider.OutlineColor = ink;
            toggle.OutlineColor = ink;
            Assert.Equal(2, Outlines(DrawSlider));
            Assert.Equal(2, Outlines(DrawToggle));

            // A round knob gets a ring.
            slider.Square = false;
            Assert.Equal(2, Outlines(DrawSlider));
        }

        [Fact]
        public void Text_measures_itself_and_cuts_a_long_line_short()
        {
            var text = new UIText { Text = "One line", FontSize = 20f, Wrap = false };
            Assert.Equal(Canvas.MeasureText(Font.Default, "One line", 20f), text.Measure());

            text.Text = "One\nTwo lines";
            Assert.Equal(Canvas.LineHeight(Font.Default, 20f) * 2f, text.Measure().Y, 0.01f);

            string cut = UIText.Shortened(Font.Default, "A long line of words that won't fit", 20f, 120f);
            Assert.EndsWith("…", cut);
            Assert.True(Canvas.MeasureText(Font.Default, cut, 20f).X <= 120f);
        }

        [Fact]
        public void Objects_under_one_are_found_by_path_and_copied_whole()
        {
            GameObject panel = Piece("Panel", new Vector2(100f, 100f));
            GameObject health = Piece("Health", new Vector2(80f, 20f), panel);
            Piece("Bar", new Vector2(80f, 4f), health).AddComponent<UIProgressBar>().Value = 0.3f;

            Assert.Same(health, panel.FindChild("Health"));
            Assert.Equal(0.3f, panel.FindChild<UIProgressBar>("Health/Bar")!.Value);
            Assert.Null(panel.FindChild("Health/Nothing"));

            Scene.Active.ApplyChanges();
            GameObject copy = health.Clone();
            Scene.Active.ApplyChanges();
            Assert.Same(panel.Transform, copy.Transform.Parent);
            Assert.NotSame(health, copy);
            Assert.Equal(0.3f, copy.FindChild<UIProgressBar>("Bar")!.Value);
        }

        private sealed class ToleranceComparer(float tolerance) : IEqualityComparer<Vector2>
        {
            public bool Equals(Vector2 a, Vector2 b) => MathF.Abs(a.X - b.X) <= tolerance && MathF.Abs(a.Y - b.Y) <= tolerance;

            public int GetHashCode(Vector2 value) => 0;
        }
    }
}
