namespace SceneGen.App
{
    /// <summary>Task-focused help shown inside the experience.</summary>
    public static class WorldManual
    {
        public class Page
        {
            public string Title;
            public string Body;
            public string[,] Controls;
            public Page(string title, string body, string[,] controls)
            { Title = title; Body = body; Controls = controls; }
        }

        public static readonly Page[] Pages = {
            new Page("Voice and text input", "Face your left palm toward you and tap Meta's menu button with your index finger and thumb. Choose Record request or Record new object. Speak, then repeat the recording gesture to send. Text requests use a PC keyboard.", new[,] {
                { "Speak", "Speak", "Say 'Add two pine trees', 'Make it sunset', or ask how to use the app. Saying 'Generate a blue teapot' explicitly requests a new shape." },
                { "Record", "Space", "Palm away: pinch index twice for general voice, or middle twice for Generate input. Repeat either to stop and send. The right wrist shows recording mode, time and microphone level." },
                { "Voice", "Voice", "Settings > Audio and voice selects Live conversation for conversation and spoken replies. Start GPT Live begins the paid session; Stop voice ends it. Mute keeps the session open." } }),
            new Page("Build a whole place", "Describe a setting, such as 'a pine forest at dusk', 'a quiet beach by the sea' or 'a small village'. The app sets sky, light, ground and water, then fills the area in layers around you. Your standing area stays clear.", new[,] {
                { "Speak", "Speak", "Say 'We were in a snowy forest' or 'Make it a beach with dunes'. Add details afterwards: 'Put a campfire in front of me', 'More trees on the left'." },
                { "Layers", "Layers", "Trees, rocks and flowers each form a group. Say 'Make the forest denser' or 'Remove the rocks'. Pinch one object to edit only that one." },
                { "Sky", "Sky", "Say 'make it night' for moon and stars, or 'let it snow'. Weather: clear, cloudy, overcast, rain, snow or storm. Ground: grass, sand, snow and more, hills or mountains, water and fog." } }),
            new Page("Select and edit objects", "Point when starting a recording to capture an object, or index-pinch to select it. It stays selected through the edit. Only one hand points at a time. Blue means library; orange means generated. Directions refer to where you look when you submit.", new[,] {
                { "Speak", "Speak", "Say 'Move this to my left', 'Make this half as large', 'Turn this around', 'Make this red', or 'Delete this'. These edits use the existing mesh." },
                { "Deselect", "Backspace", "Tap Deselect on the left wrist to clear the target. Pinch another object to select it. Y or Backspace also clears the target." },
                { "Point", "Mouse", "Extend index, curl other fingers. Relax the active hand to switch. Say 'Put a tree there', then hold your aim on the ground until the ring fills. The ray passes through objects." } }),
            new Page("Move by pointing", "Point at an object when starting a recording, or select it before speaking in Live. Say 'Move this there'. The source stays selected while you aim at the destination.", new[,] {
                { "Speak", "Speak", "Send the recording, then point at clear ground with the same hand. Wait for the destination ring." },
                { "Aim", "Mouse", "Hold your aim until the ring fills. Small movements are allowed. If tracking drops or you lower your hand, aim again." },
                { "Cancel", "Y", "Open the Meta hand menu and choose Cancel move. Y or Backspace also cancels. After 30 seconds without a destination, the object stays where it was." } }),
            new Page("Generate and revise an object", "Raise your right wrist to see the current stage and elapsed time. Tap History to see recent activity. You can make other scene edits while the object builds.", new[,] {
                { "Record", "G", "Pinch thumb and middle finger twice on either hand, palm away from you. Describe one complete object. Repeat either double pinch to send. Record new object and B / G also work." },
                { "Revise", "Revise", "Try another image keeps the description. Change description takes your next Live, recorded or typed description. Give the complete revised object." },
                { "Cancel", "Cancel", "Cancel object discards the attempt. The GPU may finish its current step first. To refine a finished object, select it and open Object actions, then Create AI variation." } }),
            new Page("Keep an object for reuse", "Select a finished generated object and choose Object actions, then Save to library. This keeps its model for later use and opens it in Library. Choose Place a copy to reuse it. Saving a world separately keeps the arrangement of objects.", new[,] {
                { "Save", "Name", "Save uses the object description as its name. On PC, Create AI variation also lets you enter a name before saving. Saving copies the model and reference image; it does not generate anything." },
                { "Library", "Library", "Choose a named object. Place a copy works offline. Delete from library removes it from the list and keeps any files that worlds still use." },
                { "Refine", "Refine", "Select a library object and describe a variation. Choose OpenAI API or Codex for the image. The original stays until the replacement is ready." } }),
            new Page("Revise and share variants", "A variation creates a new mesh. Save its result as a new library entry when you want to reuse it. Changes to one placed copy do not update other copies or overwrite earlier library entries.", new[,] {
                { "Compare", "Compare", "Save the original variant first. Place another copy and refine that copy. Give the new result a distinct name before saving it." },
                { "Share", "Share", "Close the app before copying the generated-library folder. See the generated library guide for paths and backup steps." } }),
            new Page("Choose the models", "Settings > AI models has independent image and 3D model choices. They affect the next generated object, not existing or saved objects. Settings > Connections shows which model is loaded and whether the services are ready.", new[,] {
                { "Image", "Image", "Choose an image source from the agent or the connected GPU service. Run codex login on the agent computer to use your ChatGPT plan for Codex images." },
                { "3D", "3D", "Change 3D model selects TRELLIS 1 or 2. Load selected 3D model prepares it. Wait for Ready; Retry model load repeats a failed load. Existing objects keep their original cache." },
                { "Planner", "Planner", "Choose OpenAI API or Codex subscription in Planner settings. For Codex, choose the model and reasoning effort separately. Stop Live and finish pending work before switching." } }),
            new Page("Save and reopen worlds", "Worlds stores files on this device. A world file refers to library assets and unsaved generated cache entries. Save generated results to Library before sharing a world. Wait for scene changes to finish before saving or switching.", new[,] {
                { "Save", "Save", "Save a copy writes a new dated world. Save before a major edit if you want to compare the result or go back." },
                { "Open", "Open", "Choose a saved world. Previous and Next show more saves. Missing or damaged object files leave the current world unchanged. Restore the required library or cache, then retry." },
                { "New", "New", "New empty world clears the scene. New and Open first keep one Previous world copy. A later switch replaces that recovery copy." } }),
            new Page("Controls and comfort", "Face your left palm toward you and tap Meta's menu button. The panel follows your left hand smoothly and stays open when you turn your wrist. Touch buttons with your right index finger. Press the menu button again or choose Return to world to close it.", new[,] {
                { "Wrist", "Esc", "The left Meta menu button opens and closes the menu. Controllers also use X; touch buttons with the right controller tip. Desktop uses mouse and Esc." },
                { "L stick", "WASD", "Move with the left stick or WASD. The right stick gives a 30-degree snap turn. Settings > Movement and display controls movement and snap turning." },
                { "Wrist", "Wrist", "Raise a wrist toward you for 0.6 seconds. Tap Teleport on the left wrist or say 'teleport me there', then hold your aim on dry ground. Objects do not block it. The right wrist shows activity and history." } }),
            new Page("Services and recovery", "In the Unity editor, Play starts the agent. Settings > Connections selects Local GPU, a configured Custom GPU or Saved only. Selecting a GPU does not start or stop it.", new[,] {
                { "Start", "Start", "Select Local GPU, then Start local GPU after Docker setup. Load selected 3D model prepares the model in the running service. The first load can download files." },
                { "Error", "Error", "Check the right wrist for the failed stage. Open Connections in Settings to check the image and GPU services. Planning can finish before a mesh loads." },
                { "Stop", "Stop", "Stop local GPU releases the GPU memory. Saved only reuses saved objects and cannot generate new ones." } }),
            new Page("About this experience", "AI-Driven 3D Scene Generation for Immersive VR. University of Trier. Joel Deffner and Maurice Okeke. Supervisor: Dr. Nico Feld.", new[,] {
                { "Scene", "Scene", "The agent proposes changes; Unity validates and applies them. Scene planning, source images and Live voice use separate models." },
                { "Data", "Data", "API credentials stay on the agent computer. Library files include meshes, source images and descriptions. Review those contents before sharing a personal memory object." },
                { "Create", "Create", "Create starts generation. Library holds reusable objects. Worlds holds saves. Settings has audio, models and connections." } })
        };
    }
}
