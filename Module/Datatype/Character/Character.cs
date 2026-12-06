using RumDice.Framework;

namespace RumDice.Module{
    [MyStruct]
    [DataFileType("Character")]
    public class Character: StringMap{
        public string name {get; set;} = "NoBody";
    }
}