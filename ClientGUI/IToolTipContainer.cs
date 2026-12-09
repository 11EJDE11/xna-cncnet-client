namespace ClientGUI;

public interface IToolTipContainer
{
    public ToolTip ToolTip { get; }
    public string ToolTipText { get; set; }

    /// <summary>
    /// The tooltip's delay in seconds, or null to use the client-wide delay.
    /// </summary>
    public float? ToolTipDelay { get; set; }
}
