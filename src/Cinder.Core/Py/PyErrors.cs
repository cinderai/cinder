namespace Cinder.Core;

public class PyError : Exception
{
    public PyError(string pyName, string message, Exception? inner = null) : base(message, inner)
    {
        PyName = pyName;
    }

    public string PyName { get; }

    public bool NoArgs { get; init; }

    public string PyStr => Message;

    public string PyRepr => NoArgs ? PyName + "()" : PyName + "(" + Py.Repr(Message) + ")";
}

public class ValueError : PyError
{
    public ValueError(string message) : base("ValueError", message)
    {
    }

    protected ValueError(string pyName, string message) : base(pyName, message)
    {
    }
}

public class TypeError(string message) : PyError("TypeError", message);

public class KeyError(string message) : PyError("KeyError", message);

public class RuntimeError : PyError
{
    public RuntimeError(string message) : base("RuntimeError", message)
    {
    }

    protected RuntimeError(string pyName, string message) : base(pyName, message)
    {
    }
}

public class OverflowError(string message) : PyError("OverflowError", message);

public class JsonDecodeError : ValueError
{
    public JsonDecodeError(string message, int pos) : base("JSONDecodeError", message)
    {
        Pos = pos;
    }

    public int Pos { get; }
}

public class PyTimeoutError : PyError
{
    public PyTimeoutError(string message = "") : base("TimeoutError", message)
    {
        NoArgs = message.Length == 0;
    }
}

public class PyCancelled() : PyError("CancelledError", "")
{
}
