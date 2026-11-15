# Project instructions

Whenever an agent changes this project, it must also:

- Update `CHANGELOG.md` with a concise description of the changes under the new version and the current date.
- Increase the package version in `package.json` to match the changelog entry. Use a patch increment for fixes and maintenance, a minor increment for new features, and a major increment for breaking changes.
- Group related changes from the same task into one version increment and changelog entry.
- Commit all changes made for each completed task. Leave unrelated changes out of the commit.

These requirements apply to all project changes, including documentation and agent instructions.

Keep standalone test harnesses, Unity API stubs, and their generated assemblies outside Unity-imported package directories. Use a directory ending in `~` (such as `Tests~`) or a location outside the package. Git-ignored directories such as `Temp` are still imported when this repository is used as a Unity package. Remove temporary harness files and build outputs after validation.
