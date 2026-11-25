#!/usr/bin/env bash
set -euo pipefail
JENKINS_DIR="${JENKINS_DIR:-$HOME/jenkins}"
export JENKINS_HOME="${JENKINS_HOME:-$JENKINS_DIR/home}"
export PATH="$HOME/.local/bin:$PATH"
mkdir -p "$JENKINS_HOME/init.groovy.d"
cp "$(dirname "$0")/init.groovy.d/"*.groovy "$JENKINS_HOME/init.groovy.d/"
exec java -Xmx768m \
  -Djenkins.install.runSetupWizard=false \
  -Dhudson.plugins.git.GitSCM.ALLOW_LOCAL_CHECKOUT=true \
  -jar "$JENKINS_DIR/jenkins.war" \
  --httpListenAddress=127.0.0.1 --httpPort=8080
