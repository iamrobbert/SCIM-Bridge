# Contributing

## Commit messages

Use [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/). CI checks the title of a pull request. It becomes the commit on `main`, and the next version and the changelog are made from those commits.

```
type(optional scope): description
```

Types: `feat`, `fix`, `perf`, `refactor`, `docs`, `test`, `build`, `ci`, `chore`, `style`, `revert`.

Mark a breaking change with `!` after the type, as in `feat(abstractions)!: rename IUserConnector`, or with a `BREAKING CHANGE:` footer.

## Versions

All packages share one [SemVer](https://semver.org) version.

| Commit | Before 1.0 | From 1.0 |
|---|---|---|
| `fix`, `perf` | 0.1.0 → 0.1.1 | 1.1.0 → 1.1.1 |
| `feat` | 0.1.0 → 0.2.0 | 1.1.0 → 1.2.0 |
| Breaking change | 0.1.0 → 0.2.0 | 1.1.0 → 2.0.0 |
| Other types | no release | no release |

`ScimBridge.Abstractions` is the contract with every connector, so a breaking change there breaks them all.

To go to 1.0, put `Release-As: 1.0.0` in the body of a commit on `main`.

## Releasing

1. Push to `main`. The `release` workflow opens or updates a release pull request with the next version and `CHANGELOG.md`.
2. Merge that pull request when you want to release. The workflow tags the version, runs the tests and publishes the packages to nuget.org.

Don't edit the version by hand. A version on nuget.org can be hidden but never replaced or deleted.

GitHub doesn't run CI on the release pull request, because a workflow opened it. The tests run again before anything is published.

### One-time setup

- **nuget.org:** under your user name, Trusted Publishing, add a policy with this repository's owner and name, workflow file `release.yml` and environment `nuget`.
- **GitHub, Settings > Actions > General:** turn on "Allow GitHub Actions to create and approve pull requests".
- **GitHub, Settings > Environments (optional):** add yourself as required reviewer on `nuget`, so each publish waits for your approval.
