# SDK, CLI and GitHub releases

Merging a pull request into `master` starts the release in [ci.yml](../../.github/workflows/ci.yml). The workflow tests the merged commit, packs both `VertexBPMN.Sdk` and the `VertexBPMN.Cli` .NET tool, reserves a Git tag, publishes both packages, verifies their public NuGet metadata, then publishes the GitHub release and product news. Pull requests, direct single-parent pushes without a merged PR, and manual workflow dispatches run validation only. For a push containing multiple merges, a dispatcher walks the first-parent history and queues each merge SHA separately. Each dispatched run checks out that exact commit after verifying its ancestry on master. This also covers squash and rebase merges associated with a GitHub PR. An explicitly pushed stable version tag on a commit already in `master` remains a manual release entry point.

## Describe the change in the PR

For a user-visible change, add a new, uniquely named JSON file under `docs/release-notes/`. Write the title and description for a user of the product. Describe what changed and how to use it. A guide is optional and points to a checked-in Markdown file under `docs/`. The guide link is pinned to the release commit.

```json
{
  "kind": "feature",
  "title": "n8n-Workflows als BPMN importieren",
  "description": "Im BPMN Modeler unter „Import n8n“ den JSON-Export öffnen. Der Bericht zeigt die nötige Nacharbeit je Knoten.",
  "guide": "docs/runbooks/n8n-import.md"
}
```

A new file contributes one entry to that merge. Multiple entries are supported. The largest increment wins. Use `breaking` for an incompatible contract change (major), `feature` for new functionality (minor) and `fix` for a correction (patch). The workflow also recognizes `feat:`, `feat(scope):`, conventional breaking titles such as `fix(api)!:`, and PR labels `feature`, `enhancement`, `semver:minor`, `breaking`, `breaking change` and `semver:major`. An unclassified PR receives a patch release. Without a note the merged PR title supplies the public description. Dependabot merges also produce a patch release by default.

## Credentials and publication

The NuGet trusted publisher uses owner `VertexBPMN`, repository `VertexBPMN`, workflow file `ci.yml` and the NuGet profile creator in the existing Actions secret `NUGET_USER`. The publish job exchanges GitHub OIDC for a short-lived NuGet API key. Both packages must be owned by this publisher. The dispatcher needs Actions write permission to start the per-commit runs. The tag and announcement jobs need repository Contents write permission. Repository rules must permit the workflow to create release tags and push to the existing project wiki. [NuGet Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)

CI derives the next stable version from the highest existing stable tag. Restore, build and pack pass the same `VertexReleaseVersion` to MSBuild. Only the SDK and CLI take that version. Other assemblies retain their project version because the public OpenAPI snapshot includes assembly-qualified schema IDs. A manifest check verifies both package IDs, versions and source commits before publication. After upload, CI reads the corresponding NuGet.org manifests and checks the same identities. A GitHub release appears only after both packages pass. Master and manual tag runs share a queue with up to 100 pending runs. A failed run can be retried from GitHub Actions. If a dispatch was interrupted, rerun the dispatcher or select `ci.yml` on `master` with the original full SHA in `master_commit`. This qualifies the original commit again. A previously reserved tag stays bound to its original commit. Duplicate package responses are followed by provenance verification. After the 14-day release artifact retention period, rerun all jobs to recreate the artifacts. [GitHub Actions concurrency](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax#concurrency)

## Wiki and website

The announcement job appends the version to the public wiki feed and regenerates [Produktneuigkeiten](https://github.com/VertexBPMN/VertexBPMN/wiki/Produktneuigkeiten). It links the page from Home and the sidebar. Edit feature documentation in the product repository and link it from the note. Treat `Produktneuigkeiten.md` and `produktneuigkeiten.json` in the wiki as generated files. A rerun retains existing versions, orders them numerically and preserves other wiki pages.

The public website reads the same feed to show the three latest releases with feature descriptions and guide links. This requires the website frontend containing `product-news.js` to be deployed once by its existing host. Subsequent releases become visible after the public raw-file cache refreshes. The release archive remains accessible if the feed is unavailable. The product workflow needs no cross-repository write credential.

## Verification and recovery

1. On a PR, check the release-logic tests, Release build, CI-safe suite, authentication and editor tests and the two package manifest checks.
2. On `master`, inspect the reserved tag, both NuGet package versions, the GitHub release and the wiki entry. Confirm the site section after the public feed refreshes.
3. For an interrupted upload or wiki push, rerun the failed jobs. Check the first failure if NuGet reports a different source commit or the tag points elsewhere. Published packages and tags are immutable.
4. For local checks, run `python -m unittest discover -s scripts/releases -p "test_*.py"`. To qualify the CLI as a consumer, install the locally produced package in an empty tool directory and run `vertexbpmn --help`. Additional acceptance profiles are in [Security and Release Gates](security-and-release-gates.md).
