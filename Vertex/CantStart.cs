using System.Numerics;

using Vertex.Input;
using Vertex.UI;

namespace Vertex
{
    /// <summary>
    /// What a built game shows instead of itself when it can't start (a tester's build that's run out): the reason in the
    /// middle of the window; Esc, Enter or a click closes it.
    /// </summary>
    internal sealed class CantStart(string reason) : Game
    {
        public string Reason { get; } = reason;

        public override void Load() {}

        public override void Update()
        {
            InputSystem.CursorLocked = false;
            var screen = new Vector2(Canvas.Width, Canvas.Height);
            Canvas.DrawRect(Vector2.Zero, screen, new Color(0.06f, 0.065f, 0.08f));

            // The reason, wrapped to a column, with how to close it under.
            float width = MathF.Min(560f, screen.X - 40f), size = 18f, line = size * 1.5f;
            var lines = new List<string>();
            string current = "";
            foreach (string word in Reason.Split(' '))
            {
                string tried = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && Canvas.MeasureText(Font.Default, tried, size).X > width)
                {
                    lines.Add(current);
                    current = word;
                }
                else
                {
                    current = tried;
                }
            }

            lines.Add(current);
            float y = (screen.Y - lines.Count * line - 50f) * 0.5f;
            foreach (string text in lines)
            {
                Canvas.DrawText(Font.Default, text, new Vector2((screen.X - Canvas.MeasureText(Font.Default, text, size).X) * 0.5f, y), new Color(0.93f, 0.94f, 0.96f), size);
                y += line;
            }

            const string close = "Press Esc or Enter, or click, to close";
            Canvas.DrawText(Font.Default, close, new Vector2((screen.X - Canvas.MeasureText(Font.Default, close, 14f).X) * 0.5f, y + 26f), new Color(0.6f, 0.62f, 0.68f), 14f);

            if (InputSystem.GetKeyDown(Key.Escape) || InputSystem.GetKeyDown(Key.Enter) || InputSystem.GetMouseButtonDown(MouseButton.Left)) Application.Quit();
        }
    }
}
