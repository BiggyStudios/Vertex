using Vertex.Splines;

namespace Vertex.Editor.Panels
{
    // The Spline card: how to edit it in the scene view, and the picked knot's settings.
    public sealed partial class InspectorPanel
    {
        /// <summary>Under a Spline's values: how to shape it, and the knot picked in the scene view, to set exactly.</summary>
        private float SplineBody(Spline spline, float x, float y, float width)
        {
            y += 4f;
            if (!_context.SplineTools.PickedOn(spline.GameObject) || _context.SplineTools.Knot >= spline.Knots.Count)
            {
                return Note("Click a knot in the scene view to drag it (along the ground; Shift moves it up and down) and its handles. Ctrl-click adds a knot, " +
                    "on the curve to put one between two. Delete takes the picked knot away.", x, y, width);
            }

            int knot = _context.SplineTools.Knot;
            Gui.Ui.Text(new Gui.Rect(x, y, width, 20f), $"Knot {knot + 1} of {spline.Knots.Count}", Gui.Theme.Text, bold: true);
            y += 24f;
            y = _grid.Draw(spline.Knots[knot], x, y, width);
            return Note("Delete takes it away; Escape puts it down.", x, y + 4f, width);
        }
    }
}
