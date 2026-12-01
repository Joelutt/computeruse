using System;
using System.Web.Script.Serialization;
using System.Collections.Generic;

internal static class SafetyTests
{
    static int count;
    static void Check(bool b,string name) { if (!b) throw new Exception("FAIL: "+name); count++; Console.WriteLine("PASS: "+name); }
    static string Code(Action run) { try { run(); return "none"; } catch (Exception e) { return ActionFault.Classify(e); } }
    // A fake window changes on pointer movement. A callback stands in for the system click.
    static void Scenario(string name, string second, string secondFault, string finalFault, string expected, int expectedClicks) {
        bool aimed=false; int reads=0, clicks=0;
        string code=Code(delegate { RowClickGuard.Run<string>(delegate {
            reads++; if (!aimed) return "rowA@20";
            if (secondFault!=null) throw new ActionFault(secondFault,"fixture"); return second;
        }, delegate(string _) { aimed=true; }, (a,b)=>a==b, delegate(string r) {
            if (finalFault!=null) throw new ActionFault(finalFault,"fixture"); clicks++;
        }); });
        Check(code==expected && clicks==expectedClicks && reads==2 && aimed,name);
    }
    public static int Main() {
        Scenario("stable target clicks exactly once","rowA@20",null,null,"none",1);
        Scenario("hover reordered the same row","rowA@40",null,null,"TARGET_CHANGED",0);
        Scenario("different row at identical pixel","rowB@20",null,null,"TARGET_CHANGED",0);
        Scenario("ambiguous row after pointer move",null,"ROW_NOT_UNIQUE",null,"ROW_NOT_UNIQUE",0);
        Scenario("foreground lost during verification",null,"FOCUS_CHANGED",null,"FOCUS_CHANGED",0);
        Scenario("overlay at final hit-test","rowA@20",null,"POINT_COVERED","POINT_COVERED",0);
        Scenario("pointer moved before button press","rowA@20",null,"POINTER_CHANGED","POINTER_CHANGED",0);
        var r = new InputReceipt(); Check(r.State=="not_dispatched" && r.Accepted==0,"no event sent");
        r.PointerMayHaveMoved=true; Check(r.State=="not_dispatched" && r.PointerMayHaveMoved,"hover separate from button dispatch");
        r.InFlight=true; Check(r.State=="possibly_dispatched","native call outcome unknown");
        Check(Code(()=>r.Record(0,2))=="INPUT_REJECTED" && r.State=="not_dispatched","first batch rejected");
        Check(Code(()=>r.Record(1,2))=="INPUT_PARTIAL" && r.Accepted==1 && r.State=="possibly_dispatched","partial button pair");
        r=new InputReceipt(); r.Record(64,64); Check(Code(()=>r.Record(0,4))=="INPUT_REJECTED" && r.Accepted==64 && r.State=="possibly_dispatched","later text batch rejected; earlier batch preserved");
        r=new InputReceipt(); r.Record(2,2); r.Complete=true;
        var json=new JavaScriptSerializer(); var info=json.Deserialize<Dictionary<string,object>>(json.Serialize(r.Report()));
        Check((string)info["dispatch"]=="dispatched" && !(bool)info["effectVerified"] && (int)info["acceptedEvents"]==2,"complete dispatch does not claim verified effect");
        Console.WriteLine(count+" checks passed. No native desktop input."); return 0;
    }
}
