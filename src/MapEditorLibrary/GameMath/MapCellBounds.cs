namespace MapEditorLibrary.GameMath;

/// <summary>Tests the bounds of the isometric map, including cells outside its playable rectangle.</summary>
public static class MapCellBounds
{
    public static bool Contains(int width, int height, int x, int y)
    {
        long diagonal = (long)x + y;
        long offset = (long)x - y;

        return x > 0 && y > 0 &&
               diagonal >= (long)width + 1 && diagonal <= (long)height * 2 + width &&
               Math.Abs(offset) <= (long)width - 1;
    }
}
