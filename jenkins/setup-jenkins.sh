#!/usr/bin/env bash
set -euo pipefail
JENKINS_URL="${JENKINS_URL:-http://127.0.0.1:8080}"
JENKINS_HOME="${JENKINS_HOME:-$HOME/jenkins/home}"
HERE="$(cd "$(dirname "$0")" && pwd)"
CLI="$HOME/jenkins/jenkins-cli.jar"
ENV_FILE="${ENV_FILE:-$HERE/../.env}"
curl -fsS -o "$CLI" "$JENKINS_URL/jnlpJars/jenkins-cli.jar"
cli() { java -jar "$CLI" -s "$JENKINS_URL" -auth "@$JENKINS_HOME/secrets/cli-auth" "$@"; }
cli who-am-i
mapfile -t plugins < "$HERE/plugins.txt"
cli install-plugin "${plugins[@]}" -deploy
cli safe-restart
until cli who-am-i > /dev/null 2>&1; do sleep 3; done
cli groovy = "$(realpath "$ENV_FILE")" < "$HERE/credentials.groovy"
if cli get-job RIOT-CICD > /dev/null 2>&1; then
  cli update-job RIOT-CICD < "$HERE/RIOT-CICD.xml"
else
  cli create-job RIOT-CICD < "$HERE/RIOT-CICD.xml"
fi
cli list-plugins | sort
cli list-jobs
