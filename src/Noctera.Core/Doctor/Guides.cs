namespace Noctera.Core.Doctor;

public sealed record Guide(string Title, string Intro, IReadOnlyList<string> Steps, string Note);

/// <summary>Step-by-step instructions for fixes Noctera will not make itself.</summary>
public static class Guides
{
    private static readonly Dictionary<string, Guide> All = new()
    {
        ["xmp"] = new(
            "Run memory at its rated speed",
            "Memory kits are sold with a faster profile called XMP (Intel) or EXPO (AMD). It is off until you turn it on in the BIOS.",
            [
                "Find the rated speed on the memory's box or label, e.g. DDR5-6000. If it already matches the current speed, nothing needs to change.",
                "Restart the PC and press Delete or F2 as it starts, to open the BIOS.",
                "Look for a setting called XMP, EXPO, DOCP or \"Memory profile\", often on the first screen.",
                "Choose Profile 1, then save and exit (usually F10).",
                "Back in Windows, run a Noctera scan to confirm the new speed.",
            ],
            "If the PC does not start, it will usually reset itself after a few tries. You can also turn the profile off again in the BIOS."),
        ["cable-to-gpu"] = new(
            "Plug the display into the graphics card",
            "A desktop PC has two sets of display ports. The ones high up belong to the motherboard and use the processor's basic graphics.",
            [
                "Turn the PC off.",
                "Find the graphics card's ports: a horizontal row lower down on the back of the case.",
                "Move the display cable from the upper port to one of these.",
                "Turn the PC on and run a Noctera scan again.",
            ],
            "Nothing is installed or changed in Windows."),
        ["failing-drive"] = new(
            "Save your files from a failing drive",
            "The drive has told Windows it is wearing out or has errors. It may last weeks or fail tomorrow.",
            [
                "Copy your projects and personal files from it to another drive, a shared drive or cloud storage today.",
                "Turn on Backups › Your projects in Noctera for the folders you work in, pointed at another drive.",
                "Replace the drive. For a Windows drive, a shop can clone it to a new SSD if it still reads.",
                "Run a Noctera scan afterwards to confirm the new drive reports Healthy.",
            ],
            "Noctera reads the drive's own report; it does not test or write to the drive."),
        ["move-to-ssd"] = new(
            "Move Windows to an SSD",
            "A solid-state drive starts Windows and loads apps several times faster than a spinning hard drive.",
            [
                "Buy an SSD at least as large as the space Windows and your apps use now. An NVMe drive is fastest if the motherboard has an M.2 slot.",
                "Back up your personal files.",
                "Install the SSD, then either clone the old drive with the SSD maker's free tool or install Windows fresh on it.",
                "Keep the hard drive for large files such as videos and archives.",
            ],
            "This is hardware work. A local repair shop can do it if you prefer."),
        ["dual-channel"] = new(
            "Run memory in dual channel",
            "Two matching memory sticks work in parallel, doubling bandwidth.",
            [
                "Note the exact model of the stick you have now (Noctera shows it under Memory).",
                "Buy a second stick of the same size and speed, ideally the same model.",
                "Check the motherboard manual for which two slots to use, often the second and fourth.",
                "Install it with the PC off and unplugged, then run a Noctera scan.",
            ],
            "Laptops with soldered memory cannot be upgraded this way."),
        ["more-ram"] = new(
            "Add memory for 3D work",
            "When memory runs out, Windows uses the disk instead, which is many times slower.",
            [
                "Check how many slots are free and the most memory the motherboard supports.",
                "Buy sticks matching the type and speed you have now.",
                "Install them with the PC off and unplugged, then run a Noctera scan.",
            ],
            "32 GB is comfortable for Blender and most creative apps; heavy scenes and simulations like 64 GB."),
    };

    public static Guide? For(string action) => All.GetValueOrDefault(action);
}
