# Prism Workbench: the macOS design plan

This plan describes the macOS interface of ResXTranslator. It replaces the old single-column form on the Mac. Windows keeps its own interface.

- Try the design: open [prism-workbench-prototype.html](prism-workbench-prototype.html) in a browser.
- Read the code: [Platforms/MacCatalyst/Workbench](../../ResXTranslator/Platforms/MacCatalyst/Workbench).

![The running state in dark mode. Source strands enter a glass lens and leave it as target strands. Each waiting string shows a band of light.](images/running-dark.jpg)

## 1. The idea

The app icon shows light that crosses a glass prism. The new interface makes that idea work.

Warm light enters a glass lens from the left. This light is the source. Cool light leaves the lens on the right. This light is the translation. The scene is not a picture. Every part of it reports a real state.

The old window was a form with five dialogs. It showed counts and hid the strings. The new window shows the strings. Each string changes language in its own row when its batch arrives.

### What the person sees first

| Question | Where the answer is |
|---|---|
| What do I translate? | The large name on the left of the scene |
| Into which language? | The large name on the right of the scene |
| What is the next step? | The glass capsule at the bottom |
| What happens now? | The table, the strands, and the activity pane |

## 2. The color rule

Color has one meaning in every place.

| Color | Meaning | Values |
|---|---|---|
| Warm | The source | Coral `#FF4F78` to amber `#FFB31A` |
| Cool | The translation | Mint `#36E5AF`, blue `#2AA7FF`, violet `#7D72FF` |
| Indigo | The engine and the main action | Fill `#4A35D6` in light mode, `#6A56F5` in dark mode |
| Amber on a cool strand | A request that tries again | `#FFB31A` |
| No color, with a red rim | The run failed | Scene loses its color |

Text and symbols use darker or lighter versions of these colors. `Prism.cs` holds all values. Color is never the only signal. Each state also has text.

## 3. The window

The window opens at 1240 × 800 points. The minimum is 980 × 620 points.

| Zone | Content | Behavior |
|---|---|---|
| Toolbar | Sidebar, open, export, inspector | Native glass. Every item is also in the menu bar. |
| Sidebar | Source files, then saved files | Opens for a folder, or when the app saves a file |
| Scene | Source name, lens, target name | Fills the window before a source exists, then becomes a band |
| Table | Key, source, translation | Follows the next finished row. A manual scroll stops this for six seconds. |
| Capsule | The next step, the progress, or the result | One place for the main action |
| Inspector | Settings, then activity, then the run summary | Changes with the phase of the work |

Two choices open above the window. The language list is a popover below the target name. The engine panel is a sheet with providers on the left and models on the right. It replaces three old dialogs.

![The empty state in light mode.](images/empty-light.jpg)

## 4. Effects for each action

| Action | Effect | With Reduce Motion |
|---|---|---|
| Move the pointer on a row or control | A soft light appears below it | The same |
| Press a control | It gets smaller, then returns with a spring | It fades |
| Drag a file over the window | An amber rim appears and the source strands get brighter | The rim fades in |
| Drop or open a source | A ripple starts at the drop point. The scene becomes a band. The rows rise. | The states fade |
| Choose a language | The target strands draw again and the new name appears | The name fades in |
| Connect and test a model | The spark in the lens lights | The spark fades in |
| Change the request limit | The bars grow. The scene shows the same number of strands. | The bars change at once |
| Save, restore, or draft instructions | Light passes over the text | The text fades in |
| Start a run | The capsule changes into a progress view. Light moves through each waiting row. | The bands stay still |
| A batch starts | One target strand lights for that request | The same |
| A batch finishes | The spark turns. The text appears from left to right and settles from blue to the text color. The file ring grows. | The text fades in |
| A request tries again | Its strand and its rows become amber and slow | Amber without movement |
| Stop a run | The partial text moves back to the source and disappears | The text fades |
| Finish a run | The scene flashes once. The check mark draws. The saved files rise in the sidebar. | A weaker flash |
| A run fails | The scene loses its color. The lens gets a red rim. | The same |
| Move in the language list | One highlight moves between the rows | The highlight jumps |

Translations into right-to-left languages mirror the direction of the light and the text.

## 5. Motion rules

1. Motion reports a change. It does not decorate.
2. A spring starts from the current position, so an action can interrupt it.
3. No effect blocks input.
4. The scene stops when nothing changes. It also stops when another window is in front.
5. Low Power Mode stops the quiet movement of the scene.

Measured on the development Mac, in a Debug build:

| State | Processor use of one core |
|---|---:|
| Source open, no run | 0% |
| Another window in front, no run | 0% |
| Empty window in front | about 10% |
| Run with four requests | about 27% |

## 6. Materials

Apple separates controls from content. Glass belongs to the control layer. This design follows that rule.

- The toolbar, the capsule, and the main buttons on the empty screen use Liquid Glass.
- The table, the fields, and the lists use plain surfaces.
- The sidebar and the inspector use the system material. The scene continues below them, so their tint follows the work.
- Reduce Transparency and Increase Contrast act on the system materials automatically.

Before macOS 26 the app uses the system blur and its own inspector pane. This path still needs a test on an older Mac.

## 7. Keyboard and accessibility

| Command | Keys |
|---|---|
| Open File | ⌘O |
| Open Folder | ⇧⌘O |
| Choose Language | ⌘L |
| Engine | ⌘, |
| Translate | ⌘R |
| Stop | ⌘. |
| Export as Excel | ⌘E |
| Export as CSV | ⇧⌘E |
| Show or hide the sidebar | ⌃⌘S |
| Show or hide the inspector | ⌥⌘I |

- Custom controls have a label, a value, and a role for VoiceOver.
- A row reports “Waiting”, “Translating”, “Trying again”, or its translation.
- The scene is hidden from VoiceOver, because other text carries the same state.

## 8. Architecture

```text
MAUI window
└── WorkbenchPage            adds the native interface once
    └── WorkbenchController  UISplitViewController and coordinator
        ├── Sidebar          files and saved files
        ├── Content          scene, names, table, capsule, drop target
        └── Inspector        settings, activity, summary
TranslationWorkspace         the engine without any interface
└── used by the Mac workbench and by the Windows MainPage
```

`TranslationWorkspace` came out of `MainPage`. Both platforms now share one engine. It sends events for the provider, the settings, the source, the language, the activity, the progress, and each batch. The batch event carries the translated text, and the live table needs it.

The scene is one Metal shader in an `MTKView`. The app needs no new package. If Metal is not available, every function stays on a plain background.

## 9. Behavior changes on the Mac

1. A dropped file keeps its original path. The output now goes beside the source. The old app saved it in its cache folder.
2. A drop can also be a folder.
3. A slower load cannot replace a newer choice. A run cannot start while the app reads files.
4. A model test counts only for the server that answered it.
5. Translations stay in the table after you close the result message.

## 10. Start on macOS 27

The old build did not open when built with the macOS 27 SDK. That SDK requires the scene lifecycle. `Info.plist` now has a scene manifest, and `SceneDelegate.cs` connects it.

The installed .NET workload asks for Xcode 27.2. A newer Xcode stops the build. Use this switch until you install a workload for your Xcode version:

```bash
dotnet build ResXTranslator/ResXTranslator.csproj \
  -f net10.0-maccatalyst \
  -p:ValidateXcodeVersion=false
```

## 11. Checks

| Check | Result |
|---|---|
| Debug and Release builds on macOS 27.2 with Xcode 27.3 | Passed |
| RESX file, RESX folder, Excel, and CSV through translation and saved output | Passed against a local test server |
| Excel and CSV export | Passed |
| Retry, failure, stop, wrong endpoint, model test | Passed |
| Light mode, dark mode, Reduce Motion, right-to-left text, 980 × 620 to 1500 × 900 | Checked in captures |
| Old page on the new engine | Passed on the Mac |
| Windows build | **Not done.** It needs a Windows computer. |
| macOS before 26 | **Not done.** |
| VoiceOver session and Finder drag with a real pointer | **Not done.** |
| Cloud provider with a real key | **Not done** with the new interface |

## 12. Next steps

1. Build and run the Windows target.
2. Open the Mac app and do one real translation with your provider.
3. Drag a file and a folder from Finder.
4. Use the app once with VoiceOver.
5. Test on macOS 15 if you plan to support it.

## Sources

- [Materials, Human Interface Guidelines](https://developer.apple.com/design/human-interface-guidelines/materials)
- [Adopting Liquid Glass](https://developer.apple.com/documentation/technologyoverviews/adopting-liquid-glass)
- [Toolbars](https://developer.apple.com/design/human-interface-guidelines/toolbars)
- [Sidebars](https://developer.apple.com/design/human-interface-guidelines/sidebars)
- [Motion](https://developer.apple.com/design/human-interface-guidelines/motion)
- [UIGlassEffect](https://developer.apple.com/documentation/uikit/uiglasseffect)
- [Scene lifecycle in .NET MAUI](https://learn.microsoft.com/dotnet/maui/ios/uikit-scene-lifecycle)
- [Liquid Glass changes in macOS 27](https://www.cultofmac.com/news/liquid-glass-changes-ios-27-macos-27)
