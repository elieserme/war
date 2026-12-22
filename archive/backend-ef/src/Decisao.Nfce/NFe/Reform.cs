using System.Text.Json;
using System.Xml.Linq;

namespace Decisao.Nfce;

internal sealed partial class NfeWriter
{
    // Synthetic full-rate group only. Amounts are already included in the sale price.
    private sealed class Reform
    {
        private decimal basis, state, city, federal;
        public int Count { get; private set; }

        /// <summary>Builds the reform tax detail for a single item.</summary>
        public XElement? Item(Dictionary<string,JsonElement> groups)
        {
            if (groups.Count == 3) return null;
            if (groups.Count != 6 || !groups.TryGetValue("ibs_state",out var uf) ||
                !groups.TryGetValue("ibs_city",out var mun) || !groups.TryGetValue("cbs",out var cbs))
                throw new Unsupported("tax_components");
            var classification = Text(uf,"taxClass");
            var taxable = Amount(uf,"basis");
            foreach (var group in new[] { uf,mun,cbs })
            {
                var rate = Amount(group,"rate");
                if (Text(group,"code") != "000" || Text(group,"taxClass") != classification ||
                    Amount(group,"basis") != taxable || Amount(group,"deduction") != 0 || decimal.Round(rate,4) != rate ||
                    Amount(group,"amount") != decimal.Round(taxable * rate / 100,2,MidpointRounding.AwayFromZero))
                    throw new Unsupported("ibs_cbs");
            }
            var u = Amount(uf,"amount");
            var m = Amount(mun,"amount");
            var c = Amount(cbs,"amount");
            Count++;
            basis += taxable;
            state += u;
            city += m;
            federal += c;
            // Groups the applicable reform tax components for this item.
            static XElement Group(string tag,JsonElement part,decimal value) =>
                E("g"+tag,E("p"+tag,Amount(part,"rate").ToString("0.0000",Inv)),E("v"+tag,Money(value)));
            return E("IBSCBS",E("CST","000"),E("cClassTrib",classification),
                E("gIBSCBS",E("vBC",Money(taxable)),Group("IBSUF",uf,u),Group("IBSMun",mun,m),
                    E("vIBS",Money(u+m)),Group("CBS",cbs,c)));
        }

        /// <summary>Aggregates reform tax amounts across invoice items.</summary>
        public XElement Total()
        {
            // Builds a total group from the corresponding component amounts.
            static XElement Group(string tag,decimal value) =>
                E("g"+tag,E("vDif","0.00"),E("vDevTrib","0.00"),E("v"+tag,Money(value)));
            // Adds the applicable credit information to the reform tax output.
            static XElement Credits(XElement group)
            {
                group.Add(E("vCredPres","0.00"),E("vCredPresCondSus","0.00"));
                return group;
            }
            return E("IBSCBSTot",E("vBCIBSCBS",Money(basis)),
                Credits(E("gIBS",Group("IBSUF",state),Group("IBSMun",city),E("vIBS",Money(state+city)))),
                Credits(Group("CBS",federal)));
        }
    }
}
