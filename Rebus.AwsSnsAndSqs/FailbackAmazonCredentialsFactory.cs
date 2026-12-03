using Amazon.Runtime;
using Amazon.Runtime.Credentials;

namespace Rebus.AwsSnsAndSqs
{
    public class FailbackAmazonCredentialsFactory : IAmazonCredentialsFactory
    {
        public AWSCredentials Create()
        {
            return DefaultAWSCredentialsIdentityResolver.GetCredentials();
        }
    }
}
