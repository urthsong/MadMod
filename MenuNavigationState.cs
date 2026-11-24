using System.Collections.Generic;
using MadMod;
using VRageMath;

public class MenuNavigationState
{
    // Stores the path of sub-menu indices from root (e.g., empty = root, [0] = first sub-menu)
    public List<int> MenuPath = new List<int>();
    public int SelectedIndex = 0;

    // Resolves the currently visible list of items (including an automatic "< BACK" entry)
    public List<MenuItem> GetCurrentItems(MenuItem root, out string currentTitle)
    {
        MenuItem currentFolder = root;

        // Walk down the saved path; if a sub-menu vanished on refresh, reset cleanly to root
        for (int i = 0; i < MenuPath.Count; i++)
        {
            int branchIdx = MenuPath[i];
            if (currentFolder.Children != null && branchIdx >= 0 && branchIdx < currentFolder.Children.Count && currentFolder.Children[branchIdx].IsSubMenu)
            {
                currentFolder = currentFolder.Children[branchIdx];
            }
            else
            {
                MenuPath.Clear();
                currentFolder = root;
                break;
            }
        }

        currentTitle = currentFolder.Label;
        var visibleList = new List<MenuItem>();

        // If we are inside a sub-menu, automatically insert a "< BACK" item at index 0
        if (MenuPath.Count > 0)
        {
            visibleList.Add(new MenuItem("< BACK", () =>
            {
                MenuPath.RemoveAt(MenuPath.Count - 1);
                SelectedIndex = 0;
            }));
        }

        if (currentFolder.Children != null)
        {
            visibleList.AddRange(currentFolder.Children);
        }

        return visibleList;
    }

    public void ApplyCommand(MenuCommand command, MenuItem root, bool executeBlockAction)
    {
        string title;
        var items = GetCurrentItems(root, out title);
        if (items.Count == 0)
        {
            SelectedIndex = 0;
            return;
        }

        SelectedIndex = MathHelper.Clamp(SelectedIndex, 0, items.Count - 1);

        switch (command)
        {
            case MenuCommand.Up:
                SelectedIndex = (SelectedIndex - 1 + items.Count) % items.Count;
                break;

            case MenuCommand.Down:
                SelectedIndex = (SelectedIndex + 1) % items.Count;
                break;

            case MenuCommand.Select:
                MenuItem chosen = items[SelectedIndex];

                if (MenuPath.Count > 0 && SelectedIndex == 0)
                {
                    // Clicked "< BACK" -> pops one level up on both client and server
                    chosen.OnSelect?.Invoke();
                }
                else if (chosen.IsSubMenu)
                {
                    // Adjust index if "< BACK" occupies slot 0
                    int realChildIndex = (MenuPath.Count > 0) ? SelectedIndex - 1 : SelectedIndex;
                    MenuPath.Add(realChildIndex);
                    SelectedIndex = 0;
                }
                else if (executeBlockAction)
                {
                    // Leaf action item -> only run on the server!
                    chosen.OnSelect?.Invoke();
                }
                break;

            case MenuCommand.Reset:
                MenuPath.Clear();
                SelectedIndex = 0;
                break;
        }
    }
}

