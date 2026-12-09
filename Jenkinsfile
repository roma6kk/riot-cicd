pipeline {
    agent any
    triggers {
        pollSCM('H/2 * * * *')
    }
    options {
        timestamps()
        disableConcurrentBuilds()
        buildDiscarder(logRotator(numToKeepStr: '50'))
    }
    environment {
        PATH = "${env.HOME}/.local/bin:${env.PATH}"
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_NOLOGO = '1'
        POSTGRES_USER = 'store'
        POSTGRES_DB = 'onlinestore'
        SERVER_PUBLISHED_PORT = '15000'
        BUILD_NETWORK = 'host'
        IMAGE_NAME = 'riot-server'
        IMAGE_TAG = "${env.BUILD_NUMBER}"
        DEPLOYMENT = 'riot-server'
        CONTAINER = 'server'
    }
    stages {
        stage('Checkout') {
            steps {
                checkout scm
                sh 'git log -1 --format="Получен commit %H (%an, %ad): %s"'
                sh 'git branch -a --contains HEAD'
            }
        }
        stage('Restore') {
            steps {
                sh 'dotnet --version'
                sh 'dotnet restore OnlineStore.slnx'
            }
        }
        stage('Build') {
            steps {
                sh 'dotnet build OnlineStore.slnx --configuration Release --no-restore'
                sh 'ls -l Server/bin/Release/net10.0/OnlineStore.Server.dll Client/bin/Release/net10.0/OnlineStore.Client.dll Tests/bin/Release/net10.0/OnlineStore.Tests.dll'
            }
        }
        stage('Test') {
            steps {
                withCredentials([
                    string(credentialsId: 'riot-db-password', variable: 'POSTGRES_PASSWORD'),
                    string(credentialsId: 'riot-db-password', variable: 'PGPASSWORD')
                ]) {
                    sh 'docker compose -f compose.db.yaml up -d --wait'
                    sh 'docker compose up -d --build --wait'
                    sh '''
                        ONLINESTORE_DOCKER_TESTS=1 ONLINESTORE_SERVER_PORT=$SERVER_PUBLISHED_PORT \
                        dotnet test OnlineStore.slnx --configuration Release --no-build \
                          --filter "FullyQualifiedName!~KubernetesIntegrationTests" \
                          --logger "console;verbosity=normal" --logger "trx;LogFileName=tests.trx" \
                          --results-directory TestResults
                    '''
                }
            }
            post {
                always {
                    withCredentials([
                        string(credentialsId: 'riot-db-password', variable: 'POSTGRES_PASSWORD'),
                        string(credentialsId: 'riot-db-password', variable: 'PGPASSWORD')
                    ]) {
                        sh 'docker compose down'
                        sh 'docker compose -f compose.db.yaml down'
                    }
                    archiveArtifacts artifacts: 'TestResults/*.trx', allowEmptyArchive: true
                    mstest testResultsFile: 'TestResults/*.trx', keepLongStdio: true
                }
            }
        }
        stage('Package') {
            steps {
                sh 'docker --version'
                sh 'docker info --format "Docker Engine {{.ServerVersion}}: контейнеров {{.Containers}}, образов {{.Images}}"'
                sh 'docker build --network host --build-arg APP_BUILD=$IMAGE_TAG -f Server/Dockerfile -t $IMAGE_NAME:$IMAGE_TAG .'
                sh 'docker images $IMAGE_NAME --format "{{.Repository}}:{{.Tag}}  {{.ID}}  {{.CreatedSince}}  {{.Size}}"'
                sh 'docker image inspect $IMAGE_NAME:$IMAGE_TAG --format "Образ {{index .RepoTags 0}}: ID {{.Id}}, создан {{.Created}}, размер {{.Size}} байт, ENV {{json .Config.Env}}"'
            }
        }
        stage('Deploy') {
            steps {
                sh 'kubectl version --client'
                sh 'kubectl config current-context'
                sh 'kubectl get nodes'
                sh 'minikube image load $IMAGE_NAME:$IMAGE_TAG'
                sh 'minikube image ls | grep "$IMAGE_NAME:$IMAGE_TAG"'
                sh 'kubectl set image deployment/$DEPLOYMENT $CONTAINER=$IMAGE_NAME:$IMAGE_TAG'
                sh 'kubectl rollout status deployment/$DEPLOYMENT --timeout=180s'
                sh 'kubectl get deployment $DEPLOYMENT -o wide'
                sh 'kubectl get pods -l app=$DEPLOYMENT -o wide'
                sh '''
                    ONLINESTORE_K8S_TESTS=1 ONLINESTORE_EXPECTED_BUILD=$IMAGE_TAG \
                    dotnet test OnlineStore.slnx --configuration Release --no-build \
                      --filter "FullyQualifiedName~KubernetesIntegrationTests" \
                      --logger "console;verbosity=normal"
                '''
            }
        }
    }
    post {
        success {
            echo "Pipeline завершен успешно: сборка ${env.BUILD_NUMBER}"
        }
        failure {
            echo 'Pipeline завершился ошибкой: последующие этапы не выполнялись, см. этап со статусом FAILED'
        }
    }
}
