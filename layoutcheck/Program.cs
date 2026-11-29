using DereliktVR.OpenXr;

class Program
{
    static int Main()
    {
        OpenXrBindings.AssertLayouts();
        System.Console.WriteLine("OpenXR struct layouts match.");
        return 0;
    }
}
