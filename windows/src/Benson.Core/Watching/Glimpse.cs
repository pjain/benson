namespace Benson.Core.Watching;

/// <summary>A window, small and grey: enough to see that something in it has changed, and where.</summary>
public sealed class Glimpse
{
    /// <summary>Fine enough for one digit in small print. In cells twice as wide, some digits look like others.</summary>
    public const int MostColumns = 320;
    /// <summary>How much lighter or darker a cell has to be, out of 255. A window that stands still makes nothing at all.</summary>
    public const int Difference = 3;
    /// <summary>A place is this many cells wide and high, about as large as a letter: a clock keeps to its places whatever it shows.</summary>
    public const int Place = 4;

    private readonly int _columns;
    private readonly byte[] _cells;

    private Glimpse(int columns, byte[] cells) => (_columns, _cells) = (columns, cells);

    /// <summary>Null when the window is too small to show anything.</summary>
    public static Glimpse? Of(WindowPicture picture)
    {
        int width = picture.Width, height = picture.Height, columns = Math.Min(MostColumns, width / 4);
        if (columns == 0) return null;
        int rows = Math.Min(height, Math.Max(1, (int)((long)columns * height / width)));
        ReadOnlySpan<byte> pixels = picture.Pixels;
        var ends = new int[columns];
        for (int column = 0; column < columns; column++) ends[column] = (int)((column + 1L) * width / columns);

        var cells = new byte[columns * rows];
        var sums = new long[columns];
        for (int row = 0, y = 0; row < rows; row++)
        {
            int top = y, bottom = (int)((row + 1L) * height / rows);
            Array.Clear(sums);
            for (; y < bottom; y++)
            {
                var line = pixels.Slice(y * picture.Stride, picture.Stride);
                for (int column = 0, at = 0; column < columns; column++)
                {
                    int sum = 0;
                    for (int end = ends[column] * 4; at < end; at += 4) sum += 29 * line[at] + 150 * line[at + 1] + 77 * line[at + 2];
                    sums[column] += sum;
                }
            }
            for (int column = 0, left = 0; column < columns; left = ends[column++])
            {
                long all = (long)(ends[column] - left) * (bottom - top) * 256;
                cells[row * columns + column] = (byte)((sums[column] + all / 2) / all);
            }
        }
        return new Glimpse(columns, cells);
    }

    private int PlacesAcross => _columns / Place + 1;
    public int Places => PlacesAcross * (_cells.Length / _columns / Place + 1);

    private bool HasTheShapeOf(Glimpse other) => _columns == other._columns && _cells.Length == other._cells.Length;

    /// <summary>The places that differ. Null when the window has another shape by now, so that nothing can be compared.</summary>
    public HashSet<int>? ChangesSince(Glimpse other)
    {
        if (!HasTheShapeOf(other)) return null;
        var changed = new HashSet<int>();
        if (_cells.AsSpan().SequenceEqual(other._cells)) return changed;
        for (int cell = 0; cell < _cells.Length; cell++)
            if (Math.Abs(_cells[cell] - other._cells[cell]) >= Difference) changed.Add(cell / _columns / Place * PlacesAcross + cell % _columns / Place);
        return changed;
    }

    public bool IsLike(Glimpse other)
    {
        if (!HasTheShapeOf(other)) return false;
        if (_cells.AsSpan().SequenceEqual(other._cells)) return true;
        for (int cell = 0; cell < _cells.Length; cell++)
            if (Math.Abs(_cells[cell] - other._cells[cell]) >= Difference) return false;
        return true;
    }
}
