# Test für story-merge.sh mit Wegwerf-Repositorys: Merge, Testbefehl, Push nur bei Erfolg, Konflikt, Schutz von master.
import os, subprocess, tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
SCRIPT = os.path.join(HERE, "story-merge.sh")
d = tempfile.mkdtemp()
env0 = {**os.environ, "GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@t", "GIT_COMMITTER_NAME": "t",
        "GIT_COMMITTER_EMAIL": "t@t", "GIT_CONFIG_GLOBAL": os.devnull}


def git(*a, cwd):
    return subprocess.run(["git", *a], cwd=cwd, env=env0, check=True, capture_output=True, text=True).stdout.strip()


def commit(cwd, path, text, msg):
    os.makedirs(os.path.dirname(os.path.join(cwd, path)) or cwd, exist_ok=True)
    with open(os.path.join(cwd, path), "w") as f: f.write(text)
    git("add", path, cwd=cwd); git("commit", "-q", "-m", msg, cwd=cwd)


bare = os.path.join(d, "origin.git"); git("init", "-q", "--bare", bare, cwd=d)
work = os.path.join(d, "work"); git("clone", "-q", bare, work, cwd=d)
commit(work, "README.md", "a\n", "start"); git("push", "-q", "origin", "HEAD:refs/heads/story/x", cwd=work)
git("checkout", "-q", "-b", "task/code", cwd=work); commit(work, "ProjektZeh/A.cs", "class A {}\n", "code")
git("push", "-q", "origin", "task/code", cwd=work)
git("checkout", "-q", "-b", "docs/d", "origin/story/x", cwd=work); commit(work, "docs/x.md", "d\n", "doku")
git("push", "-q", "origin", "docs/d", cwd=work)
git("checkout", "-q", "-b", "task/konflikt", "origin/story/x", cwd=work); commit(work, "README.md", "b\n", "k1")
git("push", "-q", "origin", "task/konflikt", cwd=work)
repo = os.path.join(d, "repo"); git("clone", "-q", bare, repo, cwd=d)


def run(*args, test="true"):
    env = {**env0, "MERGE_REPO": repo, "MERGE_WT": os.path.join(d, "wt"), "MERGE_TEST_CMD": test}
    return subprocess.run(["bash", SCRIPT, *args], env=env, capture_output=True, text=True)


def story_head():
    return git("rev-parse", "refs/heads/story/x", cwd=bare)


before = story_head()
r = run("story/x", "task/code", test="false")
assert r.returncode == 4 and story_head() == before, r.stdout + r.stderr          # rot: nichts gepusht
r = run("story/x", "task/code", "docs/d", test="echo Bestanden!; true")
assert r.returncode == 0 and "Hosttests: exit=0" in r.stdout, r.stdout + r.stderr
assert story_head() != before
r = run("story/x", "docs/d")                                                     # schon drin, nur Doku: kein Test
assert r.returncode == 0 and "übersprungen" in r.stdout, r.stdout
git("checkout", "-q", "-b", "task/k2", "origin/story/x", cwd=work); commit(work, "README.md", "c\n", "k2")
git("push", "-q", "origin", "task/k2", cwd=work)
head = story_head()
r = run("story/x", "task/k2", "task/konflikt")
assert r.returncode == 3 and "KONFLIKT" in r.stdout and story_head() == head, r.stdout + r.stderr
assert run("master", "task/code").returncode == 1
assert run("refs/heads/master", "task/code").returncode == 1
print("ok")
