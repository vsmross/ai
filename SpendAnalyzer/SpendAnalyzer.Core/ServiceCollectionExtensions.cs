using Amazon.DynamoDBv2;
using Amazon.S3;
using Amazon.SimpleEmail;
using Amazon.SQS;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SpendAnalyzer.Core.Config;
using SpendAnalyzer.Core.Services;

namespace SpendAnalyzer.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddSpendAnalyzerCore(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Config
        services.Configure<AwsOptions>(configuration.GetSection("Aws"));
        services.Configure<AnthropicOptions>(configuration.GetSection("Anthropic"));
        services.Configure<AppOptions>(configuration.GetSection("App"));

        // AWS SDK clients — credentials come from IAM role in EKS (no access keys in code)
        services.AddDefaultAWSOptions(configuration.GetAWSOptions());
        services.AddAWSService<IAmazonS3>();
        services.AddAWSService<IAmazonSQS>();
        services.AddAWSService<IAmazonDynamoDB>();
        services.AddAWSService<IAmazonSimpleEmailService>();

        // Core services
        services.AddSingleton<FinancialMetricsCalculator>();
        services.AddScoped<S3Service>();
        services.AddScoped<SqsService>();
        services.AddScoped<DynamoDbService>();
        services.AddScoped<SesService>();

        // Claude HTTP client with base URL pre-configured
        services.AddHttpClient<ClaudeService>((sp, client) =>
        {
            var opts = configuration.GetSection("Anthropic").Get<AnthropicOptions>()!;
            client.BaseAddress = new Uri(opts.BaseUrl);
            client.Timeout = TimeSpan.FromMinutes(3); // Claude PDF analysis can take a while
        });

        return services;
    }
}
