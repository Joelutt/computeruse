using System;
using System.Windows.Automation;

internal sealed class ActionFault : Exception
{
    internal readonly string Code;
    internal ActionFault(string code, string message) : base(message) { Code = code; }
    internal static string Classify(Exception e) {
        var fault = e as ActionFault;
        if (fault != null) return fault.Code;
        if (e is ElementNotAvailableException) return "TARGET_CHANGED";
        if (e is ArgumentException) return "INVALID_ARGUMENT";
        return "COMMAND_FAILED";
    }
}

// One CLI invocation per process. Count only SendInput events; pointer travel can trigger hover separately.
internal sealed class InputReceipt
{
    internal long Accepted { get; private set; }
    internal bool InFlight, Complete, PointerMayHaveMoved;
    internal void Record(uint accepted, int requested) {
        InFlight = false;
        Accepted += accepted;
        if (accepted != requested) throw new ActionFault(accepted == 0 ? "INPUT_REJECTED" : "INPUT_PARTIAL",
            "Windows accepted " + accepted + " of " + requested + " events in this batch. Inspect before retrying.");
    }
    internal string State { get { return Complete ? "dispatched" : (Accepted > 0 || InFlight ? "possibly_dispatched" : "not_dispatched"); } }
    internal object Report() { return new { dispatch = State, acceptedEvents = Accepted, pointerMayHaveMoved = PointerMayHaveMoved, effectVerified = false }; }
}

internal static class RowClickGuard
{
    // No real input until a fresh observation AFTER cursor movement still matches the original.
    internal static void Run<T>(Func<T> observe, Action<T> aim, Func<T,T,bool> same, Action<T> verifyAndSend) {
        T first = observe();
        aim(first);
        T current = observe();
        if (!same(first, current)) throw new ActionFault("TARGET_CHANGED", "Row identity or position changed. No click sent.");
        verifyAndSend(current);
    }
}
