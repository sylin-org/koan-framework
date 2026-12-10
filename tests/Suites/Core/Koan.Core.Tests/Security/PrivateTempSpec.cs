using Koan.Core.Security;

namespace Koan.Core.Tests.Security;

/// <summary>Sensitive temporary storage is owner-only: the shared temp root's default modes are never used.</summary>
public sealed class PrivateTempSpec
{
    [Fact]
    public void A_unique_directory_is_private_to_its_owner_and_apart_from_the_shared_temp_root()
    {
        var directory = PrivateTemp.Unique("koan-spec");
        try
        {
            Directory.Exists(directory).Should().BeTrue();
            Path.GetDirectoryName(directory).Should().NotBe(Path.TrimEndingDirectorySeparator(Path.GetTempPath()));
            if (!OperatingSystem.IsWindows())
                File.GetUnixFileMode(directory).Should().Be(PrivateTemp.OwnerDirectory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void The_private_root_is_per_account_so_users_sharing_one_temp_directory_do_not_collide()
    {
        var path = PrivateTemp.Shared();
        var root = Path.GetFileName(path);
        root.Should().StartWith("koan-private-");
        root.Should().Contain(Environment.UserName.Replace(' ', '_'));
    }

    [Fact]
    public void A_created_file_is_owner_only_and_never_replaces_an_existing_file()
    {
        var directory = PrivateTemp.Unique("koan-spec");
        try
        {
            var path = Path.Combine(directory, "payload.bin");
            using (var file = PrivateTemp.Create(path))
            {
                file.Write([1, 2, 3]);
                if (!OperatingSystem.IsWindows())
                    File.GetUnixFileMode(path).Should().Be(PrivateTemp.OwnerFile);
            }

            var again = () => PrivateTemp.Create(path);
            again.Should().Throw<IOException>();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_shared_directory_that_grants_other_users_access_is_refused()
    {
        if (OperatingSystem.IsWindows()) return;

        var name = "spec-" + Guid.NewGuid().ToString("N");
        var path = PrivateTemp.Shared(name);
        try
        {
            File.GetUnixFileMode(path).Should().Be(PrivateTemp.OwnerDirectory);
            File.SetUnixFileMode(path, PrivateTemp.OwnerDirectory | UnixFileMode.OtherRead);

            var reuse = () => PrivateTemp.Shared(name);
            reuse.Should().Throw<UnauthorizedAccessException>();
        }
        finally
        {
            Directory.Delete(path);
        }
    }
}
