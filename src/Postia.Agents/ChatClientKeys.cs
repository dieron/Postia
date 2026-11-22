namespace Postia.Agents;

/// <summary>
/// DI keys for the chat clients used by the agents.
/// The unkeyed <c>IChatClient</c> runs the feedback agents; the keyed ones serve cheaper side tasks.
/// </summary>
public static class ChatClientKeys
{
	/// <summary>Cheaper model used by the dedup/compliance judge.</summary>
	public const string Judge = "judge";
}
