using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RumDice.Framework {
    [MyStruct]
    [DataFileType("ReturnWordTable")]
    public class ReturnWordTable : AnyMap<Dictionary<string,string>> {
    }
}
