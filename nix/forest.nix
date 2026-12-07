# The forest CLI as a NativeAOT binary (ADR-0008), built from source.
# NuGet dependencies are pinned in forest-deps.json: regenerate it with scripts/update-nix-deps.sh
# whenever the CLI's packages or the .NET SDK in flake.lock change.
{
  lib,
  stdenv,
  buildDotnetModule,
  dotnetCorePackages,
  clang,
  darwin,
  openssl,
  patchelf,
  swift,
}:

let
  # One version for the whole system, bumped by release-please in Directory.Build.props.
  version = builtins.head (
    builtins.match ".*<Version>([^<]+)</Version>.*" (builtins.readFile ../Directory.Build.props)
  );
in
buildDotnetModule {
  pname = "forest";
  inherit version;

  src = lib.fileset.toSource {
    root = ../.;
    fileset =
      lib.fileset.difference
        (lib.fileset.unions [
          ../global.json
          ../Directory.Build.props
          ../Directory.Packages.props
          ../src/Cli
        ])
        (
          lib.fileset.unions [
            (lib.fileset.maybeMissing ../src/Cli/bin)
            (lib.fileset.maybeMissing ../src/Cli/obj)
          ]
        );
  };

  projectFile = "src/Cli/ContainerForest.Cli.csproj";
  nugetDeps = ./forest-deps.json;

  dotnet-sdk = dotnetCorePackages.sdk_10_0;
  # NativeAOT: one native binary, no .NET runtime at run time.
  dotnet-runtime = null;
  selfContainedBuild = true;

  # ILCompiler links by calling `clang`; the Darwin stdenv's compiler is only on PATH as `cc`.
  nativeBuildInputs = [ clang ] ++ lib.optionals stdenv.hostPlatform.isLinux [ patchelf ];
  # On macOS the runtime links Swift (CryptoKit) and libicucore, like nixpkgs' own NativeAOT test of the SDK.
  buildInputs = lib.optionals stdenv.hostPlatform.isDarwin [
    swift
    darwin.ICU
  ];

  # No wrapper: it would put LD_LIBRARY_PATH (and ICU, which InvariantGlobalization doesn't need) into the
  # environment of every git process the CLI starts. The binary is linked to $out/bin directly instead.
  executables = [ ];
  postInstall = ''
    rm -f $out/lib/forest/forest.dbg
    mkdir -p $out/bin
    ln -s $out/lib/forest/forest $out/bin/forest
  '';
  # HttpClient loads libssl with dlopen on Linux; dlopen searches the binary's RUNPATH. Added after the
  # fixup phase, which drops RUNPATH entries that no DT_NEEDED library uses.
  postFixup = lib.optionalString stdenv.hostPlatform.isLinux ''
    patchelf --add-rpath ${lib.getLib openssl}/lib $out/lib/forest/forest
  '';

  meta = {
    description = "Command-line client for container-forest, a GitOps manager for Docker containers";
    homepage = "https://github.com/container-forest/container-forest";
    license = lib.licenses.asl20;
    mainProgram = "forest";
    platforms = [
      "x86_64-linux"
      "aarch64-linux"
      "aarch64-darwin"
    ];
  };
}
