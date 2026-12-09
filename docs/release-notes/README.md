# Release notes

One file per release, named after its tag: `v0.2.0-beta.1.md`. The
[release workflow](../../.github/workflows/release.yml) refuses to publish a tag without one.

- **Write in English**, like all public text in this repository (D-017). UI strings keep their
  Portuguese label with an English gloss: **Reiniciar e atualizar** (*Restart and update*).
- Write for users first: what is new, what changed, what to watch out for. Put protocol or firmware
  compatibility notes in their own section.
- The file becomes the GitHub release description (GitHub's generated list of merged changes is
  appended) and is packed into the update, so keep it short and in plain Markdown.

Template:

```markdown
## Highlights
- …

## Changes
- …

## Compatibility
- Protocol v0. Works with firmware 0.1.x.

## Known issues
- …
```
