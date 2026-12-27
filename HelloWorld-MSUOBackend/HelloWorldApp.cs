using MSUO.Logic;

namespace HelloWorld;

public sealed class HelloWorldApp : LogicSubTree
{
    public HelloWorldApp()
    {
        SetRoot(new LogicNode("HelloWorld"));
        MountLogic(new SignUp(), "HelloWorld");
    }
}
