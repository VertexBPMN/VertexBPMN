import json
import os
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
from zipfile import ZipFile

import release


class ReleasePlanTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        original = Path.cwd()
        os.chdir(temp.name)
        self.addCleanup(os.chdir, original)
        subprocess.run(["git", "init", "-q", "-b", "master"], check=True)
        release.git("config", "user.email", "test@example.invalid")
        release.git("config", "user.name", "Release tests")
        release.git("commit", "-q", "--allow-empty", "-m", "baseline")
        release.git("tag", "v2.0.0")
        self.base = release.git("rev-parse", "HEAD")
        self.out = Path("out")
        self.commit("fix: initial change")

    def commit(self, title):
        if Path("docs").exists():
            release.git("add", "docs")
        release.git("commit", "-q", "--allow-empty", "-m", title)
        self.sha = release.git("rev-parse", "HEAD")

    def run_plan(self, name="workflow_dispatch", ref="refs/heads/master", pr=None, repo=release.PROJECT,
                 qualify=True, master_tip=None):
        event = {"before": self.base}
        if name == "workflow_dispatch" and qualify:
            event["inputs"] = {"master_commit": self.sha}
            release.git("update-ref", "refs/remotes/origin/master", master_tip or self.sha)
        if name == "pull_request":
            event["pull_request"] = pr
        Path("event.json").write_text(json.dumps(event), encoding="utf-8")
        Path("output").write_text("", encoding="utf-8")
        env = {"GITHUB_SHA": master_tip or self.sha, "SOURCE_SHA": self.sha, "GITHUB_EVENT_PATH": "event.json", "GITHUB_EVENT_NAME": name,
               "GITHUB_REF": ref, "GITHUB_REPOSITORY": repo, "GITHUB_OUTPUT": "output"}
        names = release.git("diff", "--diff-filter=A", "--name-only", self.base, self.sha, "--", "docs/release-notes").splitlines()
        with patch.object(release, "merged_pr", return_value=pr), patch.object(release, "added_pr_notes", return_value=names):
            release.plan(self.out, env)
        return Path("output").read_text().splitlines()

    def pr(self, title="Repair import", labels=()):
        return {"number": 7, "title": title, "base": {"sha": self.base}, "labels": [{"name": label} for label in labels]}

    def test_feature_fix_breaking_and_retry(self):
        self.assertEqual(self.run_plan(pr=self.pr()), ["version=2.0.1", "publish=true"])
        self.assertEqual(self.run_plan(pr=self.pr(labels=["enhancement"])), ["version=2.1.0", "publish=true"])
        self.assertEqual(self.run_plan(pr=self.pr("feat(api)!: revise contract")), ["version=3.0.0", "publish=true"])
        release.git("tag", "v2.0.1")
        release.git("tag", "v1.0.0-rc.1")
        self.assertEqual(self.run_plan(pr=self.pr()), ["version=2.0.1", "publish=true"])

    def test_pr_direct_push_dispatch_and_fork_are_preview_only(self):
        self.assertIn("publish=false", self.run_plan("pull_request", "refs/pull/7/merge", self.pr("feat: editor")))
        self.assertIn("publish=false", self.run_plan())
        self.assertIn("publish=false", self.run_plan("workflow_dispatch", pr=self.pr(), qualify=False))
        self.assertIn("publish=false", self.run_plan(repo="someone/fork"))

    def test_older_merge_stays_bound_to_its_sha_after_master_advances(self):
        merged = self.sha
        self.commit("Subsequent change on master")
        master_tip = self.sha
        release.git("switch", "--detach", "-q", merged)
        self.sha = merged
        self.assertIn("publish=true", self.run_plan(pr=self.pr(), master_tip=master_tip))
        record = json.loads((self.out / "release.json").read_text(encoding="utf-8"))
        self.assertEqual(merged, record["sha"])
        self.assertNotEqual(master_tip, record["sha"])

    def test_tag_on_master_and_refusal_of_unmerged_tag(self):
        release.git("tag", "v2.3.0")
        release.git("update-ref", "refs/remotes/origin/master", self.sha)
        self.assertEqual(self.run_plan("push", ref="refs/tags/v2.3.0"), ["version=2.3.0", "publish=true"])
        release.git("update-ref", "refs/remotes/origin/master", self.base)
        with self.assertRaises(subprocess.CalledProcessError):
            self.run_plan("push", ref="refs/tags/v2.3.0")

    def test_batch_queues_both_merges_in_first_parent_order(self):
        targets = []
        for branch in ("feature-one", "feature-two"):
            release.git("switch", "-q", "-c", branch)
            self.commit(branch)
            release.git("switch", "-q", "master")
            release.git("merge", "--no-ff", "-qm", branch, branch)
            targets.append(release.git("rev-parse", "HEAD"))
        invoked = []
        real_run = subprocess.run

        def capture(args, **kwargs):
            if args[0] == "gh":
                invoked.append(args[-1])
                return
            return real_run(args, **kwargs)

        with patch.object(subprocess, "run", side_effect=capture), patch.object(release, "merged_pr", return_value=None):
            release.dispatch_master_push(self.base, targets[-1])
        self.assertEqual(invoked, [f"master_commit={sha}" for sha in targets])

    def test_reviewed_notes_drive_version_markdown_and_idempotent_wiki(self):
        folder = Path("docs/release-notes")
        folder.mkdir(parents=True)
        Path("docs/guide.md").write_text("# How to", encoding="utf-8")
        note = {"kind": "feature", "title": "Editor", "description": "Open [Modeler].", "guide": "docs/guide.md"}
        (folder / "editor.json").write_text(json.dumps(note), encoding="utf-8")
        self.commit("Add an editor")
        self.assertEqual(self.run_plan(pr=self.pr()), ["version=2.1.0", "publish=true"])
        wiki = Path("wiki")
        wiki.mkdir()
        for name in ("Home.md", "_Sidebar.md"):
            (wiki / name).write_text("# Original\n", encoding="utf-8")
        release.update_wiki(self.out, wiki)
        first = {p.name: p.read_bytes() for p in wiki.iterdir()}
        release.update_wiki(self.out, wiki)
        self.assertEqual(first, {p.name: p.read_bytes() for p in wiki.iterdir()})
        record, = json.loads(first["produktneuigkeiten.json"])
        self.assertEqual(record["changes"][0]["guide"], f"{release.URL}/blob/{self.sha}/docs/guide.md")
        self.assertIn("Original", first["Home.md"].decode())
        self.assertIn(r"Open \[Modeler\]", first["Produktneuigkeiten.md"].decode())
        release.write_json(self.out / "release.json", {**record, "sha": self.base})
        with self.assertRaises(ValueError):
            release.update_wiki(self.out, wiki)

    def test_merged_pr_requires_the_exact_commit_and_target(self):
        pr = dict(self.pr(), merged_at="today", merge_commit_sha=self.sha,
                  base={"ref": "master", "repo": {"full_name": release.PROJECT}})
        candidates = [dict(pr, merged_at=None), dict(pr, merge_commit_sha=self.base),
                      dict(pr, base={"ref": "dev", "repo": {"full_name": release.PROJECT}})]
        pages = json.dumps([candidates, [pr]])
        with patch.object(subprocess, "check_output", return_value=pages):
            self.assertEqual(release.merged_pr(self.sha), pr)
        with patch.object(subprocess, "check_output", return_value=json.dumps([candidates])), patch("release.time.sleep"):
            self.assertIsNone(release.merged_pr(self.sha))

    def test_package_identity_and_source_commit(self):
        self.run_plan(pr=self.pr())
        for package in release.PACKAGES:
            nuspec = (f'<package xmlns="urn:nuspec"><metadata><id>{package}</id><version>2.0.1</version>'
                      f'<repository commit="{self.sha}"/></metadata></package>')
            with ZipFile(self.out / f"{package}.2.0.1.nupkg", "w") as archive:
                archive.writestr(package + ".nuspec", nuspec)
        release.verify_packages(self.out)
        record = {"tag": "v2.0.1", "sha": self.base}
        release.write_json(self.out / "release.json", record)
        with self.assertRaises(ValueError):
            release.verify_packages(self.out)


if __name__ == "__main__":
    unittest.main()
