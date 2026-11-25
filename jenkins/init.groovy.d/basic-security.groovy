import hudson.model.User
import hudson.security.FullControlOnceLoggedInAuthorizationStrategy
import hudson.security.HudsonPrivateSecurityRealm
import jenkins.model.Jenkins
import jenkins.model.JenkinsLocationConfiguration
import jenkins.security.ApiTokenProperty
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import java.security.SecureRandom

def jenkins = Jenkins.get()
def secrets = new File(jenkins.rootDir, "secrets")
secrets.mkdirs()

def ownerOnly = { File file -> Files.setPosixFilePermissions(file.toPath(), PosixFilePermissions.fromString("rw-------")) }

def passwordFile = new File(secrets, "admin-password")
if (!passwordFile.exists()) {
    def alphabet = (('a'..'z') + ('A'..'Z') + ('0'..'9')).join()
    def random = new SecureRandom()
    passwordFile.text = (1..24).collect { alphabet[random.nextInt(alphabet.length())] }.join()
    ownerOnly(passwordFile)
}

def realm = new HudsonPrivateSecurityRealm(false)
if (User.getById("admin", false) == null) {
    realm.createAccount("admin", passwordFile.text.trim())
}
jenkins.setSecurityRealm(realm)

def strategy = new FullControlOnceLoggedInAuthorizationStrategy()
strategy.setAllowAnonymousRead(false)
jenkins.setAuthorizationStrategy(strategy)
jenkins.setNumExecutors(2)
jenkins.save()

def location = JenkinsLocationConfiguration.get()
location.setUrl("http://127.0.0.1:8080/")
location.save()

def cliAuth = new File(secrets, "cli-auth")
if (!cliAuth.exists()) {
    def admin = User.getById("admin", false)
    def token = admin.getProperty(ApiTokenProperty).tokenStore.generateNewToken("automation")
    admin.save()
    cliAuth.text = "admin:" + token.plainValue
    ownerOnly(cliAuth)
}
