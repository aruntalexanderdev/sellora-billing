#!/usr/bin/env bash
# Regression cases for guard-bash.sh. Run: bash .claude/hooks/guard-bash.test.sh  (needs jq). Exit code = failures.
hook=${1:-"$(dirname "$0")/guard-bash.sh"}; fails=0
t(){ printf '%s' "$1" | jq -Rs '{tool_name:"Bash",tool_input:{command:.,description:"x"}}' | CLAUDE_PROJECT_DIR=. bash "$hook" >/dev/null 2>&1; r=$?
  if [[ $r == "$2" ]]; then s=ok; else s=FAIL; fails=$((fails+1)); fi; printf '%-4s exp=%s got=%s  %q\n' $s "$2" $r "$1"; }
# must block (2)
t 'git push --force origin feature/x' 2
t 'git push -f origin feature/x' 2
t 'git push -uf origin feature/x' 2
t 'git push origin feature/x --force' 2
t 'cd repo && git push -f' 2
t 'git push origin main' 2
t 'git push origin HEAD:main' 2
t 'git push origin HEAD:refs/heads/main' 2
t 'git push origin +main' 2
t 'git push origin analyse_copy' 2
t 'git push origin HEAD:claude_dev' 2
t 'git -C /x push --force origin feature/y' 2
t $'echo hi\ngit push -f origin feature/x' 2
t 'git push "--force" origin feature/x' 2
# must allow (0)
t 'git push -u origin chore/working-hours' 0
t 'git push --force-with-lease origin feature/x' 0
t 'git push origin feature/main-menu' 0
t $'cat > f <<EOF\n`git push` is guarded; force-push blocked\nEOF\ngh api repos/o/r/pulls -f title=x -f head=y' 0
t 'gh api repos/o/r/pulls -f body="see git push docs" -f title=x' 0
t 'git stash push -m wip' 0
t 'git log --oneline -f' 0
exit $fails
