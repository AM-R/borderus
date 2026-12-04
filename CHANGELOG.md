# Changelog

## 1.5.3

- Turning exceptions off now disables and dims the whole exceptions card.
- Suggestion drop-down text follows the theme and wraps instead of clipping or scrolling sideways.
- The rules table has a fixed height and scrolls internally, so adding rules no longer grows the window.

## 1.5.2

- Exceptions are now stored as rules with a pattern, a group and the date they were added.
- Patterns support process names, file names, masks, folders, full paths and window titles.
- The rule table has checkboxes, a select-all box and sorting by any column.
- Groups can be edited directly in the table and picked from the list of existing groups.
- The suggestion drop-down no longer truncates full paths.

## 1.5.1

- The exception input now shows a live two-column drop-down with running programs and executables found on disk.
- Added a Browse button for picking an executable from disk.
- The Add button is disabled while the field is empty and shows a green check mark when the value resolves.
- Exclusions now accept full file paths and folders, so every program inside a folder can be excluded at once.

## 1.5.0

- Added an Exceptions tab where process names can be added and removed.
- Borders, the layout flag and key sounds are skipped while a window of an excluded program is active.
- Exclusions can be disabled with one switch without losing the list.
- Running processes can be picked directly from a drop-down instead of typing names.

## 1.4.9

- Repeat speed now uses the Windows keyboard repeat settings instead of injecting synthetic key presses.
- Removed the global repeat suppression that caused doubled characters, lost keystrokes and stuck keys after lock, UAC or session changes.
- Original system repeat values are restored on exit and after an unclean shutdown.
- Layout indicator no longer polls UI Automation 20 times per second; it reacts to events, coalesces updates and shortens the cross-process walk, so typing stays responsive.

## 1.4.5

- Restored 8 ms high-priority tracking so borders stay attached during window moves and resizes.
- Removed an extra full-frame allocation and pixel copy from resize rendering.

## 1.4.4

- Added a global Enabled master switch that preserves individual feature choices.
- Added global runtime state to the tray menu and disabled feature commands when it is off.
- Kept the settings-window border above the window while tray popups open and close.

## 1.4.3

- Limited bold text to enabled feature tab headers and the Language/About tab headers.
- Restored regular font weight for all text inside tab content blocks.

## 1.4.2

- Added consistent disabled-card styling for flag, repeat-speed, sound, and motion settings.
- Added feature-aware tab-title emphasis and persistent emphasis for Language and About.
- Added localized build dates and a separate left/right default for web fields and browser apps.

## 1.4.1

- Added graphical flags to the language picker and layout preview.
- Added separate repeat speeds for character and navigation/editing keys.
- Moved key-sound playback off the character-repeat timing path.

## 1.2.13

- Added independent signed border spacing for active and inactive windows.
- Added Windows-style dark-gray tray menu colors and light checkmarks.
- Added browser field detection and stabilized the layout indicator position.
- Added optional side positioning and draggable live offset preview.

## 1.2.12

- Added the layout flag tab with field/caret positioning, content, container, size, opacity, and offsets.
- Added event-driven and 8 ms movement tracking for the layout indicator.
- Added automatic window height and fixed manual resizing.
- Added a dark-blue tray menu and custom checked-item rendering.
- Fixed layout-indicator jitter and high-DPI outward border thickness.
- Made administrator-window colors permanently visible in their own card.

## 1.2.10

- Added independent administrator-window colors.
- Added active/inactive previews and per-side border visibility.
