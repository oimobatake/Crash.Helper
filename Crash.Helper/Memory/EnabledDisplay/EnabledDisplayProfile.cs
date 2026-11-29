namespace Crash.Helper.Memory
{
    internal sealed class EnabledDisplayProfile
    {
        internal readonly uint Timestamp;
        internal readonly int Call, OriginalCall, CreateText, DeleteText, ReplaceReference, SetString, SetText, FontVtable;

        internal EnabledDisplayProfile(uint timestamp, int call, int originalCall, int createText, int deleteText,
            int replaceReference, int setString, int setText, int fontVtable)
        {
            Timestamp = timestamp;
            Call = call;
            OriginalCall = originalCall;
            CreateText = createText;
            DeleteText = deleteText;
            ReplaceReference = replaceReference;
            SetString = setString;
            SetText = setText;
            FontVtable = fontVtable;
        }
    }
}
