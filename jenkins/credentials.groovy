import com.cloudbees.plugins.credentials.CredentialsScope
import com.cloudbees.plugins.credentials.SystemCredentialsProvider
import com.cloudbees.plugins.credentials.domains.Domain
import hudson.util.Secret
import org.jenkinsci.plugins.plaincredentials.impl.StringCredentialsImpl

def envFile = new File(args.length > 0 ? args[0] : "")
if (!envFile.isFile()) {
    throw new IllegalStateException("Не найден файл .env с POSTGRES_PASSWORD")
}
def line = envFile.readLines().find { it.startsWith("POSTGRES_PASSWORD=") }
if (line == null) {
    throw new IllegalStateException("В .env нет POSTGRES_PASSWORD")
}
def password = line.substring("POSTGRES_PASSWORD=".length()).trim()

def provider = SystemCredentialsProvider.getInstance()
def store = provider.getStore()
def credential = new StringCredentialsImpl(CredentialsScope.GLOBAL, "riot-db-password",
    "Пароль PostgreSQL для тестового стека Docker Compose", Secret.fromString(password))
def existing = provider.getCredentials().find { it.id == "riot-db-password" }
if (existing == null) {
    store.addCredentials(Domain.global(), credential)
} else {
    store.updateCredentials(Domain.global(), existing, credential)
}
println "Учетные данные riot-db-password сохранены в Jenkins"
