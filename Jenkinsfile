pipeline {
    agent any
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
