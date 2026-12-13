{
  description = "container-forest: the forest CLI";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs =
    { self, nixpkgs }:
    let
      # The platforms the CLI workflow releases for, minus Windows.
      systems = [
        "x86_64-linux"
        "aarch64-linux"
        "aarch64-darwin"
      ];
      forAllSystems = f: nixpkgs.lib.genAttrs systems (system: f nixpkgs.legacyPackages.${system});
    in
    {
      packages = forAllSystems (pkgs: rec {
        forest = pkgs.callPackage ./nix/forest.nix { };
        default = forest;
      });

      overlays.default = final: _prev: {
        forest = final.callPackage ./nix/forest.nix { };
      };

      checks = forAllSystems (pkgs: {
        forest = self.packages.${pkgs.stdenv.hostPlatform.system}.forest;
      });

      formatter = forAllSystems (pkgs: pkgs.nixfmt);
    };
}
