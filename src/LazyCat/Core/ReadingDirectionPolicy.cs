namespace LazyCat.Core;

// Physical input direction maps to the next or previous logical page.
public readonly record struct ReadingDirectionPolicy(bool SpineRight, bool IsLocked)
{
    public static ReadingDirectionPolicy ForFlow(bool vertical, bool preferLeftward = false)
        => new(vertical || preferLeftward, vertical);
    public int LogicalFromPhysical(int direction) => SpineRight ? -direction : direction;
    public bool TurnsLeft(int logicalDirection) => logicalDirection > 0 != SpineRight;
}
