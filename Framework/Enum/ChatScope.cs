namespace RumDice.Framework;

[Flags]
public enum ChatScope {
    Group = 1,
    Private = 2,
    Both = Group | Private
}
