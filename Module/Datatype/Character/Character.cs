using RumDice.Framework;

namespace RumDice.Module{
    [DataFileType("Character")]
    public class Character: StringMap{
        public string name {get; set;} = "NoBody";
    }
}
