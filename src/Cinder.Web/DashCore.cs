using Cinder.Core;

namespace Cinder.Web;

public partial class Dash
{
    IAgent? CoreAgent => (Client.Core as CinderCore)?.Agent;

    public bool HasAgent() => CoreAgent != null;

    public void SetPersona(string text)
    {
        if (CoreAgent is Agent agent) agent.Persona = text;
    }
}
